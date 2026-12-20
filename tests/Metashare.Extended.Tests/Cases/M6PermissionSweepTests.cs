using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metashare.Core.ApiKeys;
using Metashare.Core.Members;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.ContributionApi;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M6-03, server-side permission checks on every action. The test enumerates every route of <c>/api/web</c>,
/// <c>/api/v1</c>, and <c>/api/contributions/v1</c> of the running server and calls each one as every kind of caller:
/// signed out, Reader, Contributor, Trusted Contributor, Moderator, Administrator, a suspended member, and members under
/// read-only and full acknowledgment restrictions. The outcome must match a declaration: the minimum role of each web
/// route in the table below, the key permissions that each Contribution API operation declares in its metadata, and
/// the read permission of the Metadata Source API. A route without a declaration fails the test, so every new route
/// must state who may call it. Refused callers get 401 or 403; permitted callers never do, whatever else their dummy
/// request gets wrong.
/// </summary>
public sealed partial class M6PermissionSweepTests(PostgresFixture postgres)
{
    /// <summary>The least privilege a web route needs. Each role includes the ones before it.</summary>
    private enum Need
    {
        Anyone,
        Member,
        Contributor,
        Moderator,
        Administrator,
    }

    private const Need Anyone = Need.Anyone;
    private const Need Member = Need.Member;
    private const Need Contributor = Need.Contributor;
    private const Need Moderator = Need.Moderator;
    private const Need Administrator = Need.Administrator;

    /// <summary>The declared minimum role of every <c>/api/web</c> route, by method and route template.</summary>
    private static readonly Dictionary<string, Need> Web = new(StringComparer.Ordinal)
    {
        // Signed out: the landing page, sign-in, setup, registration, recovery, and the logo.
        ["GET /api/web/bootstrap"] = Anyone,
        ["POST /api/web/session"] = Anyone,
        ["POST /api/web/session/second-factor"] = Anyone,
        ["POST /api/web/setup"] = Anyone,
        ["POST /api/web/registration"] = Anyone,
        ["POST /api/web/invitations/inspect"] = Anyone,
        ["POST /api/web/password-recovery/code"] = Anyone,
        ["POST /api/web/password-recovery/email"] = Anyone,
        ["POST /api/web/password-recovery/email/reset"] = Anyone,
        ["POST /api/web/account/email/verify"] = Anyone,
        ["GET /api/web/share/logo"] = Anyone,
        ["HEAD /api/web/share/logo"] = Anyone,
        ["GET /api/web/documents/"] = Anyone,
        ["GET /api/web/documents/{kind}"] = Anyone,
        ["DELETE /api/web/session"] = Anyone, // Without a session, signing out does nothing and succeeds.

        // Every signed-in member: the own account, reading the catalog, confirming and reporting, and communication.
        ["GET /api/web/account/"] = Member,
        ["GET /api/web/account/api-keys/"] = Member,
        ["POST /api/web/account/api-keys/"] = Member,
        ["DELETE /api/web/account/api-keys/{id}"] = Member,
        ["GET /api/web/account/api-usage"] = Member,
        ["GET /api/web/account/deletion/"] = Member,
        ["POST /api/web/account/deletion/"] = Member,
        ["POST /api/web/account/deletion/cancel"] = Member,
        ["PUT /api/web/account/display-name"] = Member,
        ["PUT /api/web/account/email"] = Member,
        ["POST /api/web/account/email/verification"] = Member,
        ["GET /api/web/account/notification-settings/"] = Member,
        ["PUT /api/web/account/notification-settings/"] = Member,
        ["PUT /api/web/account/password"] = Member,
        ["GET /api/web/account/picture"] = Member,
        ["PUT /api/web/account/picture"] = Member,
        ["DELETE /api/web/account/picture"] = Member,
        ["GET /api/web/account/profile"] = Member,
        ["PUT /api/web/account/profile"] = Member,
        ["POST /api/web/account/recovery-codes"] = Member,
        ["GET /api/web/account/security"] = Member,
        ["POST /api/web/account/two-factor/backup-codes"] = Member,
        ["POST /api/web/account/two-factor/disable"] = Member,
        ["POST /api/web/account/two-factor/enrollment"] = Member,
        ["POST /api/web/account/two-factor/enrollment/verify"] = Member,
        ["POST /api/web/documents/{kind}/acknowledgment"] = Member,
        ["GET /api/web/home"] = Member,
        ["GET /api/web/statistics/community"] = Member,
        ["GET /api/web/catalog/{collection}"] = Member,
        ["GET /api/web/search/suggestions"] = Member,
        ["GET /api/web/records/search"] = Member,
        ["GET /api/web/records/{id}"] = Member,
        ["GET /api/web/records/{id}/history/"] = Member,
        ["GET /api/web/images/{id}"] = Member,
        ["HEAD /api/web/images/{id}"] = Member,
        ["GET /api/web/images/{id}/thumbnail"] = Member,
        ["HEAD /api/web/images/{id}/thumbnail"] = Member,
        ["POST /api/web/identify"] = Member,
        ["GET /api/web/profile/"] = Member,
        ["GET /api/web/profile/export"] = Member,
        ["GET /api/web/list-preferences"] = Member,
        ["PUT /api/web/list-preferences"] = Member,
        ["GET /api/web/saved-searches/"] = Member,
        ["POST /api/web/saved-searches/"] = Member,
        ["GET /api/web/saved-searches/{id:guid}"] = Member,
        ["PUT /api/web/saved-searches/{id:guid}"] = Member,
        ["DELETE /api/web/saved-searches/{id:guid}"] = Member,
        ["POST /api/web/records/{videoId}/versions/{versionId}/confirm"] = Member,
        ["POST /api/web/records/{videoId}/versions/{versionId}/reports"] = Member,
        ["GET /api/web/match-reports/"] = Member,
        ["GET /api/web/match-reports/{id:guid}"] = Member,
        ["GET /api/web/content-reports/"] = Member,
        ["POST /api/web/content-reports/"] = Member,
        ["GET /api/web/content-reports/{id:guid}"] = Member,
        ["GET /api/web/members/{username}/profile"] = Member,
        ["GET /api/web/announcements/"] = Member,
        ["GET /api/web/announcements/{id:guid}"] = Member,
        ["GET /api/web/messages/"] = Member,
        ["GET /api/web/messages/{id:guid}"] = Member,
        ["POST /api/web/messages/{id:guid}/messages"] = Member,
        ["GET /api/web/notifications/"] = Member,
        ["GET /api/web/notifications/unread-count"] = Member,
        ["POST /api/web/notifications/read-all"] = Member,
        ["POST /api/web/notifications/{id:guid}/read"] = Member,
        ["GET /api/web/onboarding/"] = Member,
        ["POST /api/web/onboarding/dismiss"] = Member,
        ["POST /api/web/onboarding/steps/{step}"] = Member,

        // Contributors: drafts, submissions, artwork uploads, versions, archival and reactivation requests.
        ["GET /api/web/contributions/limits"] = Contributor,
        ["GET /api/web/contributions/drafts/"] = Contributor,
        ["POST /api/web/contributions/drafts/"] = Contributor,
        ["GET /api/web/contributions/drafts/{id:guid}"] = Contributor,
        ["PUT /api/web/contributions/drafts/{id:guid}"] = Contributor,
        ["DELETE /api/web/contributions/drafts/{id:guid}"] = Contributor,
        ["POST /api/web/contributions/drafts/{id:guid}/merge"] = Contributor,
        ["POST /api/web/contributions/drafts/{id:guid}/preview"] = Contributor,
        ["POST /api/web/contributions/drafts/{id:guid}/resolve"] = Contributor,
        ["POST /api/web/contributions/drafts/{id:guid}/submit"] = Contributor,
        ["GET /api/web/contributions/submissions/"] = Contributor,
        ["GET /api/web/contributions/submissions/{id:guid}"] = Contributor,
        ["GET /api/web/contributions/submissions/{id:guid}/comments"] = Contributor,
        ["POST /api/web/contributions/submissions/{id:guid}/comments"] = Contributor,
        ["POST /api/web/contributions/submissions/{id:guid}/copy"] = Contributor,
        ["POST /api/web/contributions/submissions/{id:guid}/preview"] = Contributor,
        ["POST /api/web/contributions/submissions/{id:guid}/revise"] = Contributor,
        ["POST /api/web/contributions/submissions/{id:guid}/withdraw"] = Contributor,
        ["POST /api/web/images"] = Contributor,
        ["DELETE /api/web/images/{id}"] = Contributor,
        ["GET /api/web/images/duplicates"] = Contributor,
        ["POST /api/web/records/{id}/versions"] = Contributor,
        ["POST /api/web/reassignment-requests"] = Contributor,
        ["GET /api/web/records/{recordId}/archival-preview"] = Contributor,
        ["GET /api/web/records/{recordId}/archival-request"] = Contributor,
        ["POST /api/web/records/{recordId}/archival-requests"] = Contributor,
        ["GET /api/web/archived-records/{recordId}"] = Contributor,

        // Moderators: review, moderation, the archive, restoration, and merges.
        ["GET /api/web/review/preferences"] = Moderator,
        ["GET /api/web/review/records/{id}/reach"] = Moderator,
        ["PUT /api/web/review/preferences"] = Moderator,
        ["GET /api/web/review/submissions/"] = Moderator,
        ["GET /api/web/review/submissions/{id:guid}"] = Moderator,
        ["GET /api/web/review/submissions/{id:guid}/comments"] = Moderator,
        ["GET /api/web/review/submissions/{id:guid}/next"] = Moderator,
        ["GET /api/web/review/submissions/{id:guid}/revisions/compare"] = Moderator,
        ["POST /api/web/review/submissions/{id:guid}/comments"] = Moderator,
        ["POST /api/web/review/submissions/{id:guid}/approve"] = Moderator,
        ["POST /api/web/review/submissions/{id:guid}/close"] = Moderator,
        ["POST /api/web/review/submissions/{id:guid}/reject"] = Moderator,
        ["POST /api/web/review/submissions/{id:guid}/request-changes"] = Moderator,
        ["POST /api/web/review/submissions/{id:guid}/require-manual-review"] = Moderator,
        ["POST /api/web/review/submissions/{id:guid}/presence"] = Moderator,
        ["DELETE /api/web/review/submissions/{id:guid}/presence"] = Moderator,
        ["GET /api/web/review/match-reports/"] = Moderator,
        ["GET /api/web/review/match-reports/{associationId:long}"] = Moderator,
        ["POST /api/web/review/match-reports/{associationId:long}/decide"] = Moderator,
        ["GET /api/web/review/match-reports/{associationId:long}/history"] = Moderator,
        ["GET /api/web/review/hash-history"] = Moderator,
        ["POST /api/web/review/hash-history/search"] = Moderator,
        ["GET /api/web/review/hash-blocks/"] = Moderator,
        ["POST /api/web/review/hash-blocks/{id:long}/lift"] = Moderator,
        ["GET /api/web/review/members/{username}/hash-contributions/"] = Moderator,
        ["POST /api/web/review/members/{username}/hash-contributions/preview"] = Moderator,
        ["POST /api/web/review/members/{username}/hash-contributions/remove"] = Moderator,
        ["GET /api/web/review/content-reports/"] = Moderator,
        ["GET /api/web/review/content-reports/{subjectKey}"] = Moderator,
        ["POST /api/web/review/content-reports/{subjectKey}/decide"] = Moderator,
        ["GET /api/web/review/content-decisions/"] = Moderator,
        ["POST /api/web/review/content-decisions/{id:guid}/reverse"] = Moderator,
        ["GET /api/web/review/content/records/{recordId}"] = Moderator,
        ["POST /api/web/review/images/{id}/visibility"] = Moderator,
        ["GET /api/web/review/merges/"] = Moderator,
        ["POST /api/web/review/merges/"] = Moderator,
        ["POST /api/web/review/merges/preview"] = Moderator,
        ["GET /api/web/review/merges/{id:guid}"] = Moderator,
        ["GET /api/web/archive/"] = Moderator,
        ["GET /api/web/archive/{recordId}"] = Moderator,
        ["POST /api/web/moderation/records/{recordId}/archive"] = Moderator,
        ["POST /api/web/moderation/records/{recordId}/reactivate"] = Moderator,
        ["GET /api/web/moderation/records/{recordId}/archived-correction"] = Moderator,
        ["POST /api/web/moderation/records/{recordId}/archived-correction"] = Moderator,
        ["POST /api/web/moderation/associations/{associationId:long}/transfer"] = Moderator,
        ["POST /api/web/moderation/videos/{videoId}/versions/{versionId}/remove"] = Moderator,
        ["GET /api/web/records/{id}/history/compare"] = Moderator,
        ["GET /api/web/records/{id}/history/{revision:int}"] = Moderator,
        ["POST /api/web/records/{id}/history/{revision:int}/restore"] = Moderator,
        ["POST /api/web/records/{id}/history/{revision:int}/restore/preview"] = Moderator,

        // Administrators: membership, settings, documents, profile, images, branding, messages, and the audit log.
        ["GET /api/web/admin/artwork/disable-preview"] = Administrator,
        ["GET /api/web/admin/audit"] = Administrator,
        ["GET /api/web/admin/dashboard"] = Administrator,
        ["GET /api/web/admin/catalog/requirements/"] = Administrator,
        ["PUT /api/web/admin/catalog/requirements/"] = Administrator,
        ["POST /api/web/admin/catalog/requirements/preview"] = Administrator,
        ["GET /api/web/admin/documents/"] = Administrator,
        ["GET /api/web/admin/documents/{kind}"] = Administrator,
        ["GET /api/web/admin/documents/{kind}/revisions/{revision:int}"] = Administrator,
        ["PUT /api/web/admin/documents/{kind}/draft"] = Administrator,
        ["DELETE /api/web/admin/documents/{kind}/draft"] = Administrator,
        ["POST /api/web/admin/documents/{kind}/publish"] = Administrator,
        ["PUT /api/web/admin/documents/{kind}/settings"] = Administrator,
        ["GET /api/web/admin/images/missing"] = Administrator,
        ["GET /api/web/admin/invitations/"] = Administrator,
        ["POST /api/web/admin/invitations/"] = Administrator,
        ["POST /api/web/admin/invitations/{id:guid}/revoke"] = Administrator,
        ["GET /api/web/admin/members/"] = Administrator,
        ["GET /api/web/admin/members/{id:guid}"] = Administrator,
        ["PUT /api/web/admin/members/{id:guid}/role"] = Administrator,
        ["POST /api/web/admin/members/{id:guid}/suspension"] = Administrator,
        ["DELETE /api/web/admin/members/{id:guid}/suspension"] = Administrator,
        ["POST /api/web/admin/members/{id:guid}/recovery-code"] = Administrator,
        ["POST /api/web/admin/members/{id:guid}/two-factor/reset"] = Administrator,
        ["GET /api/web/admin/messages/"] = Administrator,
        ["POST /api/web/admin/messages/"] = Administrator,
        ["GET /api/web/admin/messages/{id:guid}"] = Administrator,
        ["POST /api/web/admin/messages/{id:guid}/messages"] = Administrator,
        ["POST /api/web/admin/announcements/"] = Administrator,
        ["PUT /api/web/admin/announcements/{id:guid}"] = Administrator,
        ["DELETE /api/web/admin/announcements/{id:guid}"] = Administrator,
        ["GET /api/web/admin/profile-reports/"] = Administrator,
        ["GET /api/web/admin/profile-reports/{subjectKey}"] = Administrator,
        ["POST /api/web/admin/profile-reports/{subjectKey}/decide"] = Administrator,
        ["GET /api/web/admin/profile-decisions/"] = Administrator,
        ["POST /api/web/admin/profile-decisions/{id:guid}/reverse"] = Administrator,
        ["GET /api/web/admin/profile/draft"] = Administrator,
        ["POST /api/web/admin/profile/draft"] = Administrator,
        ["PUT /api/web/admin/profile/draft"] = Administrator,
        ["DELETE /api/web/admin/profile/draft"] = Administrator,
        ["POST /api/web/admin/profile/draft/preview"] = Administrator,
        ["POST /api/web/admin/profile/draft/publish"] = Administrator,
        ["GET /api/web/admin/profile/slots"] = Administrator,
        ["GET /api/web/admin/restore-review/"] = Administrator,
        ["POST /api/web/admin/restore-review/reopen"] = Administrator,
        ["GET /api/web/admin/settings/"] = Administrator,
        ["PATCH /api/web/admin/settings/"] = Administrator,
        ["POST /api/web/admin/settings/email/test"] = Administrator,
        ["PUT /api/web/admin/share-logo"] = Administrator,
        ["DELETE /api/web/admin/share-logo"] = Administrator,
        ["GET /api/web/admin/storage"] = Administrator,
        ["POST /api/web/admin/storage/verify"] = Administrator,
    };

    /// <summary>Routes that refuse with 404 to hide whether the item exists, as their tests require.</summary>
    private static readonly HashSet<string> RefusesAsNotFound = new(StringComparer.Ordinal)
    {
        "POST /api/web/review/images/{id}/visibility", // Members without moderation rights learn nothing about a use.
    };

    /// <summary>Routes that a permitted caller is not sent to, because the call would end the caller's own session.</summary>
    private static readonly HashSet<string> EndsOwnSession = new(StringComparer.Ordinal) { "DELETE /api/web/session" };

    /// <summary>The Metadata Source API: every route needs a key with the read permission.</summary>
    private static readonly string[] Source =
    [
        "GET /api/v1/artwork/{id}", "GET /api/v1/capabilities", "POST /api/v1/catalog", "POST /api/v1/lookup", "POST /api/v1/lookup/batch",
        "POST /api/v1/search", "POST /api/v1/sync", "POST /api/v1/video",
    ];

    private enum State
    {
        SignedOut,
        Active,
        Suspended,
        ReadOnly,
        FullRestriction,
    }

    private sealed record Caller(string Name, MemberClient? Client, Role? Role, State State, string? Key);

    private sealed record RouteInfo(string Method, string Template, EndpointMetadataCollection Metadata)
    {
        public string Id => $"{Method} {Template}";

        public bool Unsafe => Method is not ("GET" or "HEAD");
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task Every_route_refuses_exactly_the_callers_its_declaration_excludes()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var tess = await share.AddMemberAsync(admin, "trusted_contributor", "tess");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var sam = await share.AddMemberAsync(admin, "contributor", "sam");
        var cody = await share.AddMemberAsync(admin, "contributor", "cody");
        var rory = await share.AddMemberAsync(admin, "reader", "rory");

        // Real records, so a refusal is not a side effect of a missing one.
        var video = (await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor at dawn" })))["v"];
        var version = await carla.AddVersionAsync(video, HashScenario.Hash(4242));
        var draft = (await carla.CreateDraftAsync(CatalogScenario.NewVideo("Pending work"))).Id;
        var submission = await carla.SubmitForReviewAsync(M2Scenario.Create("s", "video", new { title = "Under review" }));
        var invitation = (await admin.InviteAsync("reader")).Id;
        var rheaId = await admin.MemberIdAsync("rhea");
        var association = await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(4242));

        // One key per member with every permission the role allows, and a key without the read permission.
        async Task<string> KeyFor(MemberClient member, Role role) =>
            (await member.CreateApiKeyAsync("All", [.. ApiKeyScopes.AllowedFor(role).ToWireList()])).Secret;
        var keys = new Dictionary<string, string>
        {
            ["admin"] = await KeyFor(admin, Role.Administrator),
            ["mona"] = await KeyFor(mona, Role.Moderator),
            ["tess"] = await KeyFor(tess, Role.TrustedContributor),
            ["carla"] = await KeyFor(carla, Role.Contributor),
            ["rhea"] = await KeyFor(rhea, Role.Reader),
            ["sam"] = await KeyFor(sam, Role.Contributor),
            ["cody"] = await KeyFor(cody, Role.Contributor),
            ["rory"] = await KeyFor(rory, Role.Reader),
        };
        var confirmOnly = (await rhea.CreateApiKeyAsync("Confirm only", "confirm")).Secret;
        var suspended = share.NewMember();
        await suspended.SignInAsync("sam");
        await admin.SuspendAsync(await admin.MemberIdAsync("sam"), new { });

        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["kind"] = "community_rules",
            ["collection"] = "videos",
            ["username"] = "carla",
            ["subjectKey"] = "record:missing:title",
            ["step"] = "identify",
            ["revision"] = "1",
            ["associationId"] = association.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["recordId"] = video,
            ["videoId"] = video,
            ["versionId"] = version,
            ["draftId"] = draft.ToString(),
            ["submissionId"] = submission.ToString(),
            ["reportId"] = Guid.NewGuid().ToString(),
            ["imageId"] = "img0000000000000000",
        };
        string Fill(string template) => Parameter().Replace(template, m =>
        {
            var name = m.Groups[1].Value;
            if (name == "id")
            {
                var before = template[..m.Index];
                return m.Groups[2].Value switch
                {
                    ":guid" when before.Contains("/submissions/", StringComparison.Ordinal) => submission.ToString(),
                    ":guid" when before.Contains("/drafts/", StringComparison.Ordinal) => draft.ToString(),
                    ":guid" when before.Contains("/admin/members/", StringComparison.Ordinal) => rheaId.ToString(),
                    ":guid" when before.Contains("/admin/invitations/", StringComparison.Ordinal) => invitation.ToString(),
                    ":guid" => "6f1b2a7e-4c1d-4a8e-9a55-0b6f1c2d3e4f",
                    ":long" => "1",
                    _ when before.Contains("/records/", StringComparison.Ordinal) => video,
                    _ => "img0000000000000000",
                };
            }
            return values[name];
        });

        var routes = share.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => new RouteInfo(m, e.RoutePattern.RawText!, e.Metadata)))
            .ToList();
        var web = routes.Where(r => r.Template.StartsWith("/api/web/", StringComparison.Ordinal)).ToList();
        var source = routes.Where(r => r.Template.StartsWith("/api/v1/", StringComparison.Ordinal)).ToList();
        var contribution = routes.Where(r => r.Template.StartsWith("/api/contributions/v1/", StringComparison.Ordinal)).ToList();

        // Every route is declared, and every declaration names a route.
        var undeclared = web.Select(r => r.Id).Except(Web.Keys).Order(StringComparer.Ordinal).ToList();
        Assert.True(undeclared.Count == 0, "Declare the least role of these web routes in M6PermissionSweepTests: " + string.Join(", ", undeclared));
        Assert.Empty(Web.Keys.Except(web.Select(r => r.Id)));
        Assert.Equal(Source.Order(StringComparer.Ordinal), source.Select(r => r.Id).Order(StringComparer.Ordinal));
        Assert.All(contribution, r => Assert.NotNull(r.Metadata.GetMetadata<ContributionOperation>()));
        Assert.True(contribution.Count >= 30);
        // No route takes a secret in its path: tokens, codes, and passwords travel in bodies or headers.
        Assert.Empty(routes.Where(r => SecretParameter().IsMatch(r.Template)).Select(r => r.Id));

        var failures = new List<string>();
        var callers = new List<Caller>
        {
            new("signed out", share.NewMember(), null, State.SignedOut, null),
            new("suspended", suspended, Role.Contributor, State.Suspended, keys["sam"]),
            new("reader", rhea, Role.Reader, State.Active, keys["rhea"]),
            new("contributor", carla, Role.Contributor, State.Active, keys["carla"]),
            new("trusted contributor", tess, Role.TrustedContributor, State.Active, keys["tess"]),
            new("moderator", mona, Role.Moderator, State.Active, keys["mona"]),
            new("administrator", admin, Role.Administrator, State.Active, keys["admin"]),
        };
        foreach (var caller in callers)
        {
            await SweepAsync(share, caller, web, source, contribution, Fill, failures);
        }
        await SweepSourceWithoutReadAsync(share, confirmOnly, source, Fill, failures);

        // Restrictions: a read-only acknowledgment request blocks writes, a full one blocks everything but resolving it.
        // Both apply to members who joined before the revision; Cody and Rory have not used their accounts yet.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.PublishDocumentAsync("community_rules", "# Rules", "read_only");
        foreach (var caller in new[] { new Caller("read-only contributor", cody, Role.Contributor, State.ReadOnly, keys["cody"]), new("read-only reader", rory, Role.Reader, State.ReadOnly, keys["rory"]) })
        {
            await SweepAsync(share, caller, web, source, contribution, Fill, failures);
        }
        await cody.AcknowledgeAsync("community_rules", 1);
        await rory.AcknowledgeAsync("community_rules", 1);
        await admin.AcknowledgeAsync("community_rules", 1);
        await admin.PublishDocumentAsync("privacy_policy", "# Privacy", "full");
        foreach (var caller in new[] { new Caller("restricted contributor", cody, Role.Contributor, State.FullRestriction, keys["cody"]), new("restricted reader", rory, Role.Reader, State.FullRestriction, keys["rory"]) })
        {
            await SweepAsync(share, caller, web, source, contribution, Fill, failures);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} outcomes differ from the declarations:\n" + string.Join("\n", failures));
    }

    private static bool Allowed(Caller caller, RouteInfo route, Need need)
    {
        var rank = caller.Role switch
        {
            null => 0,
            Role.Reader => 1,
            Role.Contributor or Role.TrustedContributor => 2,
            Role.Moderator => 3,
            _ => 4,
        };
        var roleAllows = need == Anyone || rank >= (int)need;
        return caller.State switch
        {
            State.SignedOut or State.Suspended => need == Anyone,
            State.Active => roleAllows,
            State.ReadOnly => roleAllows && (!route.Unsafe || route.Metadata.GetMetadata<ExemptFromWriteChecksAttribute>() is not null),
            State.FullRestriction => need == Anyone || (roleAllows && route.Metadata.GetMetadata<AllowWhileRestrictedAttribute>() is not null),
            _ => false,
        };
    }

    private static async Task SweepAsync(
        TestShare share, Caller caller, List<RouteInfo> web, List<RouteInfo> source, List<RouteInfo> contribution, Func<string, string> fill, List<string> failures)
    {
        foreach (var route in web)
        {
            var allowed = Allowed(caller, route, Web[route.Id]);
            if (allowed && EndsOwnSession.Contains(route.Id) && caller.State != State.SignedOut)
            {
                continue;
            }
            using var request = new HttpRequestMessage(new HttpMethod(route.Method), fill(route.Template));
            if (route.Unsafe)
            {
                request.Content = JsonContent.Create(new { });
            }
            using var response = await caller.Client!.Http.SendAsync(request);
            var status = !allowed && RefusesAsNotFound.Contains(route.Id) && response.StatusCode == HttpStatusCode.NotFound
                ? HttpStatusCode.Forbidden
                : response.StatusCode;
            Check(failures, caller.Name, route.Id, allowed, status, await response.Content.ReadAsStringAsync());
        }
        if (caller.State is State.Active or State.ReadOnly or State.FullRestriction)
        {
            var bootstrap = await caller.Client!.RefreshAsync();
            if (bootstrap.Session is null)
            {
                failures.Add($"{caller.Name}: the sweep ended the caller's own session");
            }
        }

        // The bearer APIs with the caller's key, or without any key when signed out.
        using var api = share.NewApiClient(caller.Key);
        var role = caller.Role ?? Role.Reader;
        var effective = ApiKeyScopes.AllowedFor(role);
        foreach (var route in source)
        {
            var allowed = caller.State is State.Active or State.ReadOnly;
            using var response = await SendApiAsync(api, route, fill);
            Check(failures, caller.Name, route.Id, allowed, response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        foreach (var route in contribution)
        {
            var operation = route.Metadata.GetMetadata<ContributionOperation>()!;
            var granted = operation.AnyOf ? (effective & operation.Required) != 0 : (effective & operation.Required) == operation.Required;
            // Only the three read-only batch POSTs bypass the write gate. Validation stays blocked.
            var read = !route.Unsafe || operation.Id is "resolveRecords" or "batchRecords" or "checkRecords";
            var allowed = granted && (caller.State == State.Active || (caller.State == State.ReadOnly && read));
            using var response = await SendApiAsync(api, route, fill);
            Check(failures, caller.Name, route.Id, allowed, response.StatusCode, await response.Content.ReadAsStringAsync());
        }
    }

    private static async Task SweepSourceWithoutReadAsync(TestShare share, string key, List<RouteInfo> source, Func<string, string> fill, List<string> failures)
    {
        using var api = share.NewApiClient(key);
        foreach (var route in source)
        {
            using var response = await SendApiAsync(api, route, fill);
            Check(failures, "key without read", route.Id, allowed: false, response.StatusCode, await response.Content.ReadAsStringAsync());
        }
    }

    private static async Task<HttpResponseMessage> SendApiAsync(HttpClient api, RouteInfo route, Func<string, string> fill)
    {
        var request = new HttpRequestMessage(new HttpMethod(route.Method), fill(route.Template)[1..].Replace("api/", "", StringComparison.Ordinal));
        if (route.Unsafe)
        {
            request.Content = JsonContent.Create(new { });
            request.Headers.Add(ContributionApiFilter.IdempotencyHeader, Guid.NewGuid().ToString("N"));
        }
        return await api.SendAsync(request);
    }

    /// <summary>Answers with 401 or 403 that decide the request itself rather than refuse the caller.</summary>
    private static readonly HashSet<string> DomainCodes = new(StringComparer.Ordinal)
    {
        "invalid_credentials", // A wrong password at sign-in.
        "sign_in_expired", // A second factor without a pending sign-in.
        "own_match", // Confirming one's own match.
    };

    private static void Check(List<string> failures, string caller, string route, bool allowed, HttpStatusCode status, string body)
    {
        var code = CodeOf(body);
        var refused = status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden && !DomainCodes.Contains(code);
        if (allowed == refused)
        {
            failures.Add($"{caller}: {route} answered {(int)status} {code} but the declaration {(allowed ? "permits" : "refuses")} it");
        }
    }

    private static string CodeOf(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.Length == 0 ? "{}" : body);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("code", out var code) ? code.GetString() ?? "" : "";
        }
        catch (JsonException)
        {
            return Encoding.UTF8.GetByteCount(body) + " bytes";
        }
    }

    [GeneratedRegex(@"\{(\w+)(:[^}]*)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();

    [GeneratedRegex(@"\{\w*(token|code|secret|password)\w*(:[^}]*)?\}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretParameter();
}
