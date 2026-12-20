using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-15, enforcement everywhere: one hidden field value, two hidden record titles (one of them archived afterwards),
/// one hidden image use, and one hidden profile picture are absent from every read endpoint of the web API and the
/// Metadata Source API, and the Contribution API for members without review rights, also for the member who uploaded
/// the image. The test
/// enumerates the routes of the running server, so a new read endpoint must be added to the parameter table below
/// and is then scanned like the others, including every read route of the Contribution API with a key.
/// </summary>
public sealed class M3ContentRestrictionSweepTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M3-15")]
    public async Task Hidden_content_is_absent_from_every_read_endpoint_of_the_web_api_and_the_metadata_source_api()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var rae = await share.AddMemberAsync(admin, "reader", "rae");

        // A studio, a video that links it with a description, a gallery, and a file version, and a second video whose
        // cover is a byte-identical upload of the first video's cover.
        var bytes = TestImages.Jpeg(1200, 800);
        var cover = await carla.UploadAsync(bytes);
        var still = await carla.UploadAsync(TestImages.Jpeg(1024, 576));
        var shared = await cleo.UploadAsync(bytes);
        // Carla's profile picture, and a person whose IMDb ID other proposals will try to take.
        using (var picture = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(600, 600)))
        {
            await MemberClient.Expect(picture, HttpStatusCode.OK);
        }
        var pictureId = (await carla.GetAsync<ProfilePictureDto>("/api/web/account/picture")).ImageId!;
        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        var studio = (await admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "Mooncrest Pictures" })))["s"];
        var person = (await admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Thistlebane Okoro", externalId1 = "nm0700777" })))["p"];
        var harborDraft = await carla.CreateDraftAsync(M2Scenario.Create("v", "video", new
        {
            title = "Harbor at dawn",
            description = "Quillwort slander about the harbor master",
            studioIds = new[] { studio },
            imageIds = new[] { cover.Id, still.Id },
            coverImageId = cover.Id,
        }));
        var harbor = (await admin.ApproveAsync((await carla.PreviewAndSubmitAsync(harborDraft)).SubmissionId!.Value, 1)).RecordIds!["v"];
        var pier = await ImageScenario.PublishVideoWithImagesAsync(cleo, admin, "Pier at dusk", shared.Id);
        await carla.AddVersionAsync(harbor, new { oshash = PacanidoFixture.KnownOsHash });

        // Another member reports the three items; a Moderator hides them.
        var subjects = new[]
        {
            (await rae.ReportFieldAsync(harbor, "description")).Str("subjectKey"),
            (await rae.ReportFieldAsync(studio, "name", "The studio name is a slur.")).Str("subjectKey"),
            (await rae.ReportImageAsync(cover.Id)).Str("subjectKey"),
            (await rae.ReportFieldAsync(person, "name", "The person's name is a slur.")).Str("subjectKey"),
        };
        foreach (var subject in subjects)
        {
            await mona.DecideAsync(subject, "hide", "Breaks the share rules.");
        }
        // The person is archived after the hide; its name stays hidden in the archive too.
        await mona.ArchiveAsync(person, "Placeholder entry.");
        // Carla's profile is hidden by an Administrator, which hides her picture, display name, and bio (M5: decision 0028).
        await carla.PutAsync<JsonObject>("/api/web/account/display-name", new { displayName = "Vexmoor the Loud" });
        await carla.PutAsync<JsonObject>("/api/web/account/profile", new { bio = "Bramblewick insults everyone." });
        var profileSubject = (await rae.ReportProfileAsync("carla")).Str("subjectKey");
        await admin.DecideAsync(profileSubject, "hide", "The picture breaks the share rules.");

        // The scanning members work with what they can see: an edit submitted for review with a comment, and a draft.
        var visible = await cleo.RecordAsync(harbor);
        visible["recordedOn"] = "2021-01-01";
        var submission = await cleo.SubmitForReviewAsync(M2Scenario.Edit(harbor, "video", 1, visible));
        await cleo.CommentAsync(submission, "Recorded on a winter morning.", asReviewer: false);
        var draft = await cleo.CreateDraftAsync(CatalogScenario.NewVideo("Harbor at dawn"));
        // A draft that takes the withheld person's IMDb ID and links the archived, withheld person.
        var claiming = await cleo.CreateDraftAsync(
            M2Scenario.Create("n", "person", new { name = "Other Okoro", externalId1 = "nm0700777" }),
            M2Scenario.Create("o", "studio", new { name = "Okoro Films", ownerPersonId = person }));
        var key = (await rhea.CreateApiKeyAsync("Library")).Secret;

        string[] secrets = ["Quillwort", "Mooncrest", studio, cover.Id, "Thistlebane", pictureId];

        // Every GET route of the web API, the Metadata Source API, and the Contribution API, with values for its parameters.
        var routes = share.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Pattern: PatternOf(e.RoutePattern), Methods: e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []))
            .Where(e => e.Pattern.StartsWith("/api/", StringComparison.Ordinal))
            .ToList();
        var collections = new[] { "videos", "people", "studios", "categories", "genres", "tags", "sources" };
        var queries = new[] { "", "?q=Mooncrest", "?q=Harbor", "?q=Quillwort", "?q=Pictures" };
        var parameters = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["/api/web/catalog/{collection}"] = [.. collections.SelectMany(c => queries.Select(q => $"/api/web/catalog/{c}{q}")),
                // Filters by the withheld studio, the hidden person, and missing metadata (M5 search, decision record 0025).
                $"/api/web/catalog/videos?studio={studio}", $"/api/web/catalog/videos?studioNot={studio}", $"/api/web/catalog/videos?person={person}",
                "/api/web/catalog/videos?missing=description", "/api/web/catalog/videos?missing=studioIds&q=Harbor", "/api/web/catalog/videos?incomplete=true"],
            ["/api/web/search/suggestions"] = [.. queries.Select(q => $"/api/web/search/suggestions{q}")],
            ["/api/web/saved-searches/{id}"] = [$"/api/web/saved-searches/{Guid.Empty}"],
            ["/api/web/records/search"] = [.. new[] { "studio", "video" }.SelectMany(t => queries.Select(q => $"/api/web/records/search{(q.Length == 0 ? "?" : q + "&")}type={t}"))],
            ["/api/web/records/{id}"] = [$"/api/web/records/{harbor}", $"/api/web/records/{studio}", $"/api/web/records/{pier}"],
            ["/api/web/records/{id}/history"] = [$"/api/web/records/{harbor}/history", $"/api/web/records/{studio}/history"],
            ["/api/web/records/{id}/history/compare"] = [$"/api/web/records/{harbor}/history/compare?from=1", $"/api/web/records/{studio}/history/compare?from=1"],
            ["/api/web/records/{id}/history/{revision}"] = [$"/api/web/records/{harbor}/history/1", $"/api/web/records/{studio}/history/1"],
            ["/api/web/records/{recordId}/archival-request"] = [$"/api/web/records/{harbor}/archival-request", $"/api/web/records/{studio}/archival-request"],
            ["/api/web/records/{recordId}/archival-preview"] = [$"/api/web/records/{harbor}/archival-preview", $"/api/web/records/{studio}/archival-preview", $"/api/web/records/{person}/archival-preview"],
            ["/api/web/moderation/records/{recordId}/archived-correction"] = [$"/api/web/moderation/records/{person}/archived-correction"],
            ["/api/web/archive/{recordId}"] = [$"/api/web/archive/{harbor}", $"/api/web/archive/{studio}", $"/api/web/archive/{person}"],
            ["/api/web/archived-records/{recordId}"] = [$"/api/web/archived-records/{harbor}", $"/api/web/archived-records/{studio}", $"/api/web/archived-records/{person}"],
            ["/api/web/contributions/drafts/{id}"] = [$"/api/web/contributions/drafts/{draft.Id}", $"/api/web/contributions/drafts/{claiming.Id}"],
            ["/api/web/contributions/submissions/{id}"] = [$"/api/web/contributions/submissions/{submission}"],
            ["/api/web/contributions/submissions/{id}/comments"] = [$"/api/web/contributions/submissions/{submission}/comments"],
            ["/api/web/review/submissions/{id}"] = [$"/api/web/review/submissions/{submission}"],
            ["/api/web/review/submissions/{id}/comments"] = [$"/api/web/review/submissions/{submission}/comments"],
            ["/api/web/review/submissions/{id}/next"] = [$"/api/web/review/submissions/{submission}/next"],
            ["/api/web/review/submissions/{id}/revisions/compare"] = [$"/api/web/review/submissions/{submission}/revisions/compare"],
            ["/api/web/review/merges/{id}"] = [$"/api/web/review/merges/{Guid.Empty}"],
            ["/api/web/images/{id}"] = [$"/api/web/images/{cover.Id}", $"/api/web/images/{still.Id}", $"/api/web/images/{shared.Id}"],
            ["/api/web/images/{id}/thumbnail"] = [$"/api/web/images/{cover.Id}/thumbnail", $"/api/web/images/{still.Id}/thumbnail"],
            ["/api/web/admin/members/{id}"] = [$"/api/web/admin/members/{carla.Id()}"],
            ["/api/web/documents/{kind}"] = ["/api/web/documents/rules", "/api/web/documents/privacy"],
            ["/api/web/admin/documents/{kind}"] = ["/api/web/admin/documents/rules"],
            ["/api/web/admin/documents/{kind}/revisions/{revision}"] = ["/api/web/admin/documents/rules/revisions/1"],
            ["/api/web/match-reports/{id}"] = [$"/api/web/match-reports/{Guid.Empty}"],
            ["/api/web/review/match-reports/{associationId}"] = ["/api/web/review/match-reports/1"],
            ["/api/web/review/match-reports/{associationId}/history"] = ["/api/web/review/match-reports/1/history"],
            ["/api/web/review/members/{username}/hash-contributions"] = ["/api/web/review/members/carla/hash-contributions"],
            ["/api/web/content-reports/{id}"] = [$"/api/web/content-reports/{Guid.Empty}"],
            ["/api/web/review/content-reports/{subjectKey}"] = [.. subjects.Select(s => $"/api/web/review/content-reports/{Uri.EscapeDataString(s)}")],
            ["/api/web/review/content/records/{recordId}"] = [$"/api/web/review/content/records/{harbor}", $"/api/web/review/content/records/{studio}"],
            ["/api/web/review/records/{id}/reach"] = [$"/api/web/review/records/{studio}/reach", $"/api/web/review/records/{person}/reach"],
            ["/api/web/review/content-decisions"] = [$"/api/web/review/content-decisions?recordId={harbor}"],
            ["/api/web/admin/profile-reports/{subjectKey}"] = [$"/api/web/admin/profile-reports/{Uri.EscapeDataString(profileSubject)}"],
            ["/api/web/admin/profile-decisions"] = ["/api/web/admin/profile-decisions?username=carla"],
            ["/api/web/members/{username}/profile"] = ["/api/web/members/carla/profile", "/api/web/members/cleo/profile"],
            ["/api/web/announcements/{id}"] = [$"/api/web/announcements/{Guid.Empty}"],
            ["/api/web/messages/{id}"] = [$"/api/web/messages/{Guid.Empty}"],
            ["/api/web/admin/messages/{id}"] = [$"/api/web/admin/messages/{Guid.Empty}"],
            ["/api/v1/artwork/{id}"] = [$"v1/artwork/{cover.Id}", $"v1/artwork/{still.Id}", $"v1/artwork/{shared.Id}", $"v1/artwork/{pictureId}"],
            ["/api/contributions/v1/records"] = [.. new[] { "studio", "video", "person" }.SelectMany(t => new[] { "Mooncrest", "Harbor", "Quillwort", "Pictures", "Thistlebane" }
                .Select(q => $"/api/contributions/v1/records?type={t}&q={q}"))],
            ["/api/contributions/v1/records/{recordId}"] = [$"/api/contributions/v1/records/{harbor}", $"/api/contributions/v1/records/{studio}", $"/api/contributions/v1/records/{pier}", $"/api/contributions/v1/records/{person}"],
            ["/api/contributions/v1/archived-records/{recordId}"] = [$"/api/contributions/v1/archived-records/{person}", $"/api/contributions/v1/archived-records/{harbor}"],
            ["/api/contributions/v1/drafts/{draftId}"] = [$"/api/contributions/v1/drafts/{draft.Id}", $"/api/contributions/v1/drafts/{claiming.Id}"],
            ["/api/contributions/v1/submissions/{submissionId}"] = [$"/api/contributions/v1/submissions/{submission}"],
            ["/api/contributions/v1/submissions/{submissionId}/comments"] = [$"/api/contributions/v1/submissions/{submission}/comments"],
            ["/api/contributions/v1/submissions/{submissionId}/revisions/{revision}"] = [$"/api/contributions/v1/submissions/{submission}/revisions/1"],
            ["/api/contributions/v1/images/{imageId}"] = [$"/api/contributions/v1/images/{cover.Id}", $"/api/contributions/v1/images/{still.Id}", $"/api/contributions/v1/images/{shared.Id}", $"/api/contributions/v1/images/{pictureId}"],
            ["/api/contributions/v1/images/{imageId}/thumbnail"] = [$"/api/contributions/v1/images/{cover.Id}/thumbnail", $"/api/contributions/v1/images/{still.Id}/thumbnail"],
            ["/api/contributions/v1/match-reports/{reportId}"] = [$"/api/contributions/v1/match-reports/{Guid.Empty}"],
        };
        var gets = routes.Where(r => r.Methods.Contains("GET")).Select(r => r.Pattern).Distinct().Order(StringComparer.Ordinal).ToList();
        var unclassified = gets.Where(p => p.Contains('{', StringComparison.Ordinal) && !parameters.ContainsKey(p)).ToList();
        Assert.True(unclassified.Count == 0, "Add parameter values for these read endpoints to the sweep: " + string.Join(", ", unclassified));
        Assert.Empty(parameters.Keys.Except(gets));
        var sourceRoutes = routes.Where(r => r.Pattern.StartsWith("/api/v1/", StringComparison.Ordinal)).Select(r => r.Pattern).Order(StringComparer.Ordinal);
        Assert.Equal(["/api/v1/artwork/{id}", "/api/v1/capabilities", "/api/v1/catalog", "/api/v1/lookup", "/api/v1/lookup/batch", "/api/v1/search",
            "/api/v1/sync", "/api/v1/video"], sourceRoutes);

        var webUrls = gets.Where(p => p.StartsWith("/api/web/", StringComparison.Ordinal))
            .SelectMany(p => parameters.TryGetValue(p, out var urls) ? urls : [p]).ToList();
        foreach (var member in new[] { rhea, cleo, carla })
        {
            var ok = new HashSet<string>(StringComparer.Ordinal);
            foreach (var url in webUrls)
            {
                using var response = await member.Http.GetAsync(url, TestContext.Current.CancellationToken);
                var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                foreach (var secret in secrets)
                {
                    Assert.False(body.Contains(secret, StringComparison.OrdinalIgnoreCase), $"GET {url} as {member.Username} returned hidden content ({Array.IndexOf(secrets, secret)}): {body}");
                }
                // Carla's own account still shows her the hidden display name and bio so she knows what to change.
                if (member != carla)
                {
                    Assert.False(body.Contains("Vexmoor", StringComparison.OrdinalIgnoreCase) || body.Contains("Bramblewick", StringComparison.OrdinalIgnoreCase),
                        $"GET {url} as {member.Username} returned Carla's hidden display name or bio: {body}");
                }
                if (response.IsSuccessStatusCode)
                {
                    ok.Add(url);
                }
            }
            // The member profile page is reachable and leaves out the hidden parts.
            Assert.Contains("/api/web/members/carla/profile", ok);
            // The sweep reached the member-facing pages that hold the record, not only error responses.
            foreach (var reached in new[]
            {
                "/api/web/home", $"/api/web/records/{harbor}", $"/api/web/records/{pier}", "/api/web/catalog/videos", "/api/web/catalog/studios",
                "/api/web/catalog/videos?q=Harbor", "/api/web/records/search?type=video", $"/api/web/records/{harbor}/history", "/api/web/notifications",
                $"/api/web/images/{still.Id}", $"/api/web/images/{shared.Id}", "/api/web/account/picture",
            })
            {
                Assert.True(ok.Contains(reached), $"GET {reached} failed for {member.Username}.");
            }
            if (member != rhea)
            {
                // Contributors reach the archival preview of a visible record, never of a withheld one.
                Assert.Contains($"/api/web/records/{harbor}/archival-preview", ok);
                Assert.DoesNotContain($"/api/web/records/{studio}/archival-preview", ok);
            }
            if (member == cleo)
            {
                Assert.Contains($"/api/web/contributions/drafts/{claiming.Id}", ok);
            }
            Assert.DoesNotContain($"/api/web/images/{cover.Id}", ok);
            Assert.DoesNotContain($"/api/web/images/{cover.Id}/thumbnail", ok);
            Assert.DoesNotContain($"/api/web/records/{studio}", ok);
        }
        Assert.Contains($"/api/web/contributions/submissions/{submission}", webUrls);

        // Reads that use POST: the duplicate preview of a draft and of a submission revision.
        foreach (var (path, body) in new (string, object)[]
        {
            ($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version }),
            ($"/api/web/contributions/drafts/{claiming.Id}/preview", new { version = claiming.Version }),
            ($"/api/web/contributions/submissions/{submission}/preview", new { revision = 1, items = new object[] { M2Scenario.Edit(harbor, "video", 1, visible) } }),
            // Identify a video (M5-04): the answer carries only IDs; a withheld video misses.
            ("/api/web/identify", new { oshash = PacanidoFixture.KnownOsHash }),
        })
        {
            using var response = await cleo.SendAsync(HttpMethod.Post, path, body);
            await MemberClient.Expect(response, HttpStatusCode.OK);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.All(secrets, s => Assert.False(text.Contains(s, StringComparison.OrdinalIgnoreCase), $"POST {path} returned hidden content."));
        }

        // The Contribution API: every read route with a key of each scanning member that holds all four permissions,
        // and the previews, which read like the web app's.
        var contributionUrls = gets.Where(p => p.StartsWith("/api/contributions/v1/", StringComparison.Ordinal))
            .SelectMany(p => parameters.TryGetValue(p, out var urls) ? urls : [p]).ToList();
        foreach (var member in new[] { cleo, carla })
        {
            using var contributions = share.NewApiClient((await member.CreateApiKeyAsync("Sweep", "read", "confirm", "contribute", "manage_submissions")).Secret);
            var ok = new HashSet<string>(StringComparer.Ordinal);
            using (var list = await contributions.GetAsync("/api/contributions/v1/submissions", TestContext.Current.CancellationToken))
            {
                var checkpoint = (await list.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["checkpoint"]!.GetValue<string>();
                contributionUrls.Add($"/api/contributions/v1/submission-changes?checkpoint={checkpoint}");
            }
            foreach (var url in contributionUrls)
            {
                using var response = await contributions.GetAsync(url, TestContext.Current.CancellationToken);
                var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                foreach (var secret in secrets)
                {
                    Assert.False(body.Contains(secret, StringComparison.OrdinalIgnoreCase), $"GET {url} with {member.Username}'s key returned hidden content ({Array.IndexOf(secrets, secret)}): {body}");
                }
                if (response.IsSuccessStatusCode)
                {
                    ok.Add(url);
                }
            }
            foreach (var reached in new[]
            {
                "/api/contributions/v1/capabilities", $"/api/contributions/v1/records/{harbor}", $"/api/contributions/v1/records/{pier}",
                "/api/contributions/v1/records?type=video&q=Harbor", "/api/contributions/v1/drafts",
                "/api/contributions/v1/submissions",
            })
            {
                Assert.True(ok.Contains(reached), $"GET {reached} failed for {member.Username}.");
            }
            Assert.DoesNotContain($"/api/contributions/v1/records/{studio}", ok);
            // The archived person's name is hidden, so the archived record is withheld like a published one.
            Assert.DoesNotContain($"/api/contributions/v1/archived-records/{person}", ok);
            Assert.DoesNotContain($"/api/contributions/v1/images/{cover.Id}", ok);
            Assert.DoesNotContain($"/api/contributions/v1/images/{cover.Id}/thumbnail", ok);
            if (member == cleo)
            {
                Assert.Contains($"/api/contributions/v1/submissions/{submission}", ok);
                Assert.Contains($"/api/contributions/v1/submissions/{submission}/comments", ok);
                Assert.Contains($"/api/contributions/v1/drafts/{claiming.Id}", ok);
            }
            if (member == cleo)
            {
                foreach (var (path, body) in new (string, object)[]
                {
                    ("/api/contributions/v1/proposals/validate", new { items = new object[] { new { @ref = harbor, type = "video", action = "edit", baseRevision = 1, changes = new { recordedOn = "2021-01-02" } } } }),
                    ($"/api/contributions/v1/drafts/{draft.Id}/validate", new { version = draft.Version }),
                    ($"/api/contributions/v1/drafts/{claiming.Id}/validate", new { version = claiming.Version }),
                    ($"/api/contributions/v1/submissions/{submission}/validate", new { revision = 1, items = new object[] { new { @ref = harbor, changes = new { recordedOn = "2021-01-03" } } } }),
                })
                {
                    using var response = await contributions.PostAsJsonAsync(path, body, TestContext.Current.CancellationToken);
                    var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                    Assert.True(response.StatusCode == HttpStatusCode.OK, $"POST {path} returned {(int)response.StatusCode}: {text}");
                    Assert.All(secrets, s => Assert.False(text.Contains(s, StringComparison.OrdinalIgnoreCase), $"POST {path} returned hidden content: {text}"));
                }
            }
            contributionUrls.RemoveAt(contributionUrls.Count - 1);
        }

        // The Metadata Source API: discovery, every collection, search, and lookup of the video's file.
        using var api = share.NewApiClient(key);
        var sourceTexts = new List<string>();
        using (var capabilities = await api.GetAsync("v1/capabilities", TestContext.Current.CancellationToken))
        {
            sourceTexts.Add(await capabilities.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        foreach (var collection in collections)
        {
            var page = await SourceApi.CatalogAsync(api, new { collection, limit = 100 });
            sourceTexts.AddRange(page.Items.Select(i => i.ToJsonString()));
            foreach (var query in new[] { "Mooncrest", "Harbor", "Quillwort", "Pictures" })
            {
                sourceTexts.AddRange((await SourceApi.SearchAsync(api, new { collection, limit = 100, query })).Items.Select(i => i.ToJsonString()));
            }
        }
        var (status, match) = await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash);
        Assert.Equal(HttpStatusCode.OK, status);
        sourceTexts.Add(match!.ToJsonString());
        using (var batch = await api.PostAsJsonAsync("v1/lookup/batch",
            new { items = new[] { new { id = 1, hashes = new { oshash = PacanidoFixture.KnownOsHash } } } }, TestContext.Current.CancellationToken))
        {
            await MemberClient.Expect(batch, HttpStatusCode.OK);
            sourceTexts.Add(await batch.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        using (var snapshot = await api.PostAsJsonAsync("v1/sync", IndexApi.Request(100)))
        {
            await MemberClient.Expect(snapshot, HttpStatusCode.OK);
            sourceTexts.Add(await snapshot.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        foreach (var video in new[] { harbor, pier })
        {
            sourceTexts.Add((await IndexApi.FetchAsync(api, video)).ToJsonString());
        }
        // Artwork: the hidden cover and the hidden profile picture answer 404; the visible gallery images are delivered.
        foreach (var url in parameters["/api/v1/artwork/{id}"])
        {
            using var artwork = await api.GetAsync(url, TestContext.Current.CancellationToken);
            var hidden = url.EndsWith(cover.Id, StringComparison.Ordinal) || url.EndsWith(pictureId, StringComparison.Ordinal);
            Assert.True(artwork.StatusCode == (hidden ? HttpStatusCode.NotFound : HttpStatusCode.OK), $"GET {url} returned {(int)artwork.StatusCode}.");
        }
        var sourceText = string.Join("\n", sourceTexts);
        Assert.Contains("Harbor at dawn", sourceText, StringComparison.Ordinal);
        Assert.Contains("Pier at dusk", sourceText, StringComparison.Ordinal);
        Assert.All(secrets, s => Assert.False(sourceText.Contains(s, StringComparison.OrdinalIgnoreCase), "The Metadata Source API returned hidden content."));

        // Authorized reviewers still inspect everything.
        var inspected = (await mona.GetAsync<JsonObject>($"/api/web/review/content/records/{harbor}")).ToJsonString();
        Assert.Contains("Quillwort", inspected, StringComparison.Ordinal);
        Assert.Contains(cover.Id, inspected, StringComparison.Ordinal);
    }

    private static string PatternOf(RoutePattern pattern) =>
        "/" + string.Join("/", pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart parameter => "{" + parameter.Name + "}",
            RoutePatternSeparatorPart separator => separator.Content,
            _ => "",
        }))));
}
