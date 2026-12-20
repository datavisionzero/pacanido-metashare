using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Statistics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Metashare.Extended.Tests.Load;

/// <summary>
/// M6-08 capacity scenario, the extended suite <c>load</c> (decision record 0031). A share with 100,000 published videos
/// written by <see cref="CatalogGenerator"/> serves, all at once, 100 signed-in sessions that browse, search (including
/// typo and alias queries), open records, and load Home with its totals; parallel batch lookups of 100 hashes through
/// the Metadata Source API with matches and misses; contributors submitting while reviewers approve; and sign-ins. It records
/// actual concurrency, latency per operation (median, p95, p99), outcomes by status, database and object storage size,
/// and the hardware and versions, and writes them to a Markdown report. It has no latency thresholds. It fails on any
/// response that is neither a success nor a deliberate refusal, and on any broken invariant: a duplicate or wrong match,
/// a partial publication, a stranded lock, or counters that differ from the requests sent.
/// </summary>
[Collection(LoadCollection.Name)]
public sealed class M6LoadTests(PostgresFixture postgres, ObjectStorageFixture storage, ITestOutputHelper output)
{
    private static int Setting(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var value) && value > 0 ? value : fallback;

    [Fact]
    [Trait("Suite", "load")]
    [Trait("Case", "M6-08")]
    public async Task A_share_with_100000_videos_serves_sessions_lookups_and_reviews_at_once_with_every_invariant_intact()
    {
        var videos = Setting("METASHARE_LOAD_VIDEOS", 100_000);
        var seconds = Setting("METASHARE_LOAD_SECONDS", 180);
        var sessionCount = Setting("METASHARE_LOAD_SESSIONS", 100);
        var lookupClients = Setting("METASHARE_LOAD_LOOKUP_CLIENTS", 10);
        var signInLoops = Setting("METASHARE_LOAD_SIGNIN_LOOPS", 3);
        var contributorCount = Math.Max(2, sessionCount / 5);
        var moderatorCount = Math.Max(2, sessionCount / 25);
        var shape = CatalogShape.Capacity with
        {
            Videos = videos,
            People = Math.Max(50, videos / 5),
            Studios = Math.Max(10, videos * 3 / 200),
            Tags = Math.Max(20, Math.Min(400, videos / 250)),
        };
        var report = new StringBuilder();
        var before = await HostSnapshotAsync();

        // PostgreSQL as the bundled deployment runs it: the pinned image with its default settings (durable writes,
        // max_connections 100) and the deployment's 256 MB of shared memory, not the fast disposable settings of the
        // integration suite. Docker hosts differ in their default /dev/shm (64 MB on GitHub's runners, several GB on
        // some desktops), so the size is set explicitly.
        var databasePassword = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var builder = new PostgreSqlBuilder(PostgresFixture.Image)
            .WithDatabase("metashare").WithUsername("metashare").WithPassword(databasePassword)
            .WithCommand("-c", "fsync=on", "-c", "synchronous_commit=on", "-c", "full_page_writes=on")
            .WithCreateParameterModifier(parameters => (parameters.HostConfig ??= new()).ShmSize = PostgresFixture.SharedMemoryBytes);
        if (Setting("METASHARE_TEST_LOAD_POSTGRES_PORT", 0) is > 0 and var port)
        {
            builder = builder.WithPortBinding(port, PostgreSqlBuilder.PostgreSqlPort);
        }
        await using var container = builder.Build();
        await container.StartAsync();
        var sharedMemory = (await container.ExecAsync(["df", "-k", "/dev/shm"])).Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Last()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
        Assert.Equal((PostgresFixture.SharedMemoryBytes / 1024).ToString(CultureInfo.InvariantCulture), sharedMemory);
        var connection = new NpgsqlConnectionStringBuilder(container.GetConnectionString());
        var database = new TestDatabase(connection.Host!, connection.Port, connection.Database!, connection.Username!, connection.Password!);

        // Credentials and unknown hashes of the scenario, held in memory only so the log scan can look for them.
        var secrets = new ConcurrentQueue<string>();
        secrets.Enqueue(TestShare.DefaultSetupCode);
        var unknownSent = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var logScan = new StreamingLogScan(secrets, unknownSent);
        var bucket = await storage.CreateBucketAsync();
        await using var images = await ImageShare.StartOnBucketAsync(postgres, bucket, services =>
        {
            logScan.Install(services);
            ClientAddressStartupFilter.Install(services);
            // The production limits for rapid web actions apply; their refusals are deliberate.
            services.Replace(ServiceDescriptor.Singleton(MemberActionLimits.Default));
        }, database: database);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var writes = 1;
        async Task AdminWrite(Func<Task> write)
        {
            // The Administrator sets up 100 members faster than the per-minute write limit allows a person to; the fake
            // clock moves a minute forward instead of the test waiting.
            if (++writes % 50 == 0)
            {
                share.Clock.Advance(TimeSpan.FromSeconds(61));
            }
            await write();
        }
        await AdminWrite(async () => Assert.True((await admin.VerifyStorageAsync()).Verified));
        await AdminWrite(() => admin.SetArtworkAsync(true));

        // 1. The catalog, written directly to PostgreSQL.
        var catalog = await CatalogGenerator.WriteAsync(share.Services, database.ConnectionString, shape, admin.Id(), share.Clock.GetUtcNow());
        var knownHashes = catalog.VideoByHash.Keys.ToArray();

        // 2. Members, each registering from an address of its own like separate people, and API keys for the lookups.
        var members = new List<(MemberClient Client, string Role)>();
        var addresses = 0;
        async Task<MemberClient> Register(string role, string username)
        {
            CreatedInvitationDto? invitation = null;
            await AdminWrite(async () => invitation = await admin.InviteAsync(role));
            var member = share.NewMember();
            var address = Interlocked.Increment(ref addresses);
            member.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, $"10.20.{address / 200}.{address % 200 + 1}");
            var session = await member.PostAsync<SessionDto>("/api/web/registration", new
            {
                invitationToken = invitation!.Token,
                username,
                password = TestShare.PasswordFor(username),
            });
            member.Adopt(session);
            return member;
        }
        var moderators = new List<MemberClient>();
        for (var i = 0; i < moderatorCount; i++)
        {
            var moderator = await Register("trusted_contributor", $"mod{i:000}");
            await M2Scenario.ExecuteAsync(share.Database, $"UPDATE members SET role = 'moderator' WHERE username = 'mod{i:000}'");
            moderators.Add(moderator);
            members.Add((moderator, "moderator"));
        }
        var contributors = new List<MemberClient>();
        for (var i = 0; i < contributorCount; i++)
        {
            var contributor = await Register("contributor", $"con{i:000}");
            contributors.Add(contributor);
            members.Add((contributor, "contributor"));
        }
        for (var i = members.Count; i < sessionCount; i++)
        {
            members.Add((await Register("reader", $"rdr{i:000}"), "reader"));
        }
        var readers = members.Where(m => m.Role == "reader").Select(m => m.Client).ToList();
        var lookupKeys = new List<(Guid Member, string KeyId, string Secret)>();
        foreach (var reader in readers.Take(lookupClients))
        {
            var key = await reader.CreateApiKeyAsync("Load library");
            lookupKeys.Add((reader.Id(), key.Key.Id, key.Secret));
        }
        foreach (var secret in lookupKeys.Select(k => k.Secret)
            .Concat(members.Select(m => TestShare.PasswordFor(m.Client.Username)))
            .Concat(members.SelectMany(m => m.Client.Cookies.GetAllCookies()).Where(c => c.Name.Contains("session", StringComparison.Ordinal)).Select(c => c.Value)))
        {
            secrets.Enqueue(secret);
        }

        // 3. The traffic. The fake clock follows real time so the rapid-action windows move as they would.
        var recorder = new LoadRecorder();
        using var stop = new CancellationTokenSource();
        var clockWatch = Stopwatch.StartNew();
        var clockMoved = TimeSpan.Zero;
        var clockTask = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var elapsed = clockWatch.Elapsed;
                share.Clock.Advance(elapsed - clockMoved);
                clockMoved = elapsed;
                try
                {
                    await Task.Delay(200, stop.Token);
                }
                catch (OperationCanceledException)
                {
                }
            }
        });
        var sampler = recorder.SampleConcurrencyAsync(stop.Token);
        var connectionSamples = new ConcurrentQueue<ConnectionSample>();
        var poolLimit = share.Services.GetRequiredService<Metashare.Server.Hosting.MetashareOptions>().DatabaseMaxConnections;
        var connectionSampler = Task.Run(async () =>
        {
            // PostgreSQL backends once a second, over one connection of the test's own, separated by kind (decision
            // record 0031). Parallel query workers carry the application name of the client connection they work for,
            // but they use background worker slots, not connection slots, so they are counted apart. The test's own
            // connections (catalog writer, checks, this sampler) carry no application name.
            await using var watcher = new NpgsqlConnection(database.ConnectionString);
            await watcher.OpenAsync();
            while (!stop.IsCancellationRequested)
            {
                await using var count = new NpgsqlCommand("""
                    SELECT count(*) FILTER (WHERE backend_type = 'client backend' AND application_name = 'metashare'),
                           count(*) FILTER (WHERE backend_type = 'parallel worker' AND application_name = 'metashare'),
                           count(*) FILTER (WHERE backend_type = 'client backend' AND application_name <> 'metashare'),
                           count(*) FILTER (WHERE backend_type = 'client backend')
                    FROM pg_stat_activity
                    """, watcher);
                await using (var reader = await count.ExecuteReaderAsync())
                {
                    await reader.ReadAsync();
                    connectionSamples.Enqueue(new ConnectionSample(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)));
                }
                await Pause(new Random(), 1000, 1000, stop.Token);
            }
        });
        var lookups = new LookupTally();
        var submissions = new ConcurrentQueue<SubmissionTrace>();
        var approvals = new ConcurrentQueue<(Guid Submission, Dictionary<string, string>? RecordIds)>();
        var wrongMatches = 0;
        var rejections = 0;
        var submissionHashes = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var submissionCounter = 0;
        var editPool = catalog.VideoIds.Take(40).ToArray();

        async Task Browse(MemberClient member, int index)
        {
            var random = new Random(1000 + index);
            while (!stop.IsCancellationRequested)
            {
                var roll = random.Next(100);
                var (operation, path) = roll switch
                {
                    < 10 => ("home", "/api/web/home"),
                    < 22 => ("browse:videos", $"/api/web/catalog/videos?sort={Pick(random, ["recent", "name", "releaseDate"])}&page={random.Next(1, 30)}"),
                    < 26 => ("browse:people", $"/api/web/catalog/people?page={random.Next(1, 30)}"),
                    < 30 => ("browse:filtered", $"/api/web/catalog/videos?person={catalog.PersonIds[random.Next(Math.Min(200, catalog.PersonIds.Length))]}&tag={catalog.TagIds[random.Next(Math.Min(20, catalog.TagIds.Length))]}"),
                    < 38 => ("search:title", $"/api/web/catalog/videos?q={Uri.EscapeDataString(TitleQuery(random, catalog))}"),
                    < 46 => ("search:typo", $"/api/web/catalog/people?q={Uri.EscapeDataString(Typo(random, catalog.PersonNames[random.Next(catalog.PersonNames.Length)]))}"),
                    < 54 => ("search:alias", $"/api/web/catalog/people?q={Uri.EscapeDataString(catalog.PersonAliases[random.Next(catalog.PersonAliases.Length)].Alias)}"),
                    < 62 => ("search:suggestions", $"/api/web/search/suggestions?q={Uri.EscapeDataString(catalog.VideoTitles[random.Next(catalog.VideoTitles.Length)][..4])}"),
                    < 88 => ("open:video", $"/api/web/records/{catalog.VideoIds[random.Next(catalog.VideoIds.Length)]}"),
                    < 94 => ("open:person", $"/api/web/records/{catalog.PersonIds[random.Next(catalog.PersonIds.Length)]}"),
                    _ => ("open:studio", $"/api/web/records/{catalog.StudioIds[random.Next(catalog.StudioIds.Length)]}"),
                };
                await recorder.SendAsync(operation, () => member.Http.GetAsync(path));
                await Pause(random, 100, 500, stop.Token);
            }
        }

        async Task Lookup((Guid Member, string KeyId, string Secret) key, int index)
        {
            var random = new Random(2000 + index);
            using var api = share.NewApiClient(key.Secret);
            while (!stop.IsCancellationRequested)
            {
                // 100 items: about two thirds generated matches, the rest misses that the share has never seen.
                var items = new List<(int Id, string Hash, string? Expected)>(100);
                for (var i = 0; i < 100; i++)
                {
                    if (random.Next(3) > 0)
                    {
                        var hash = knownHashes[random.Next(knownHashes.Length)];
                        items.Add((i, hash, catalog.VideoByHash[hash]));
                    }
                    else
                    {
                        var unknown = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
                        if (catalog.VideoByHash.ContainsKey(unknown) || submissionHashes.ContainsKey(unknown))
                        {
                            continue;
                        }
                        unknownSent.TryAdd(unknown, 0);
                        items.Add((i, unknown, null));
                    }
                }
                var (status, body) = await recorder.SendAsync("lookup:batch100", () => api.PostAsJsonAsync("v1/lookup/batch",
                    new { items = items.Select(i => new { id = i.Id, hashes = new { oshash = i.Hash } }) }));
                lookups.Request(key.KeyId);
                if (status != HttpStatusCode.OK)
                {
                    continue;
                }
                var results = JsonNode.Parse(body)!["results"]!.AsArray();
                var expected = items.ToDictionary(i => i.Id);
                foreach (var result in results)
                {
                    var item = expected[result!["id"]!.GetValue<int>()];
                    var outcome = result["status"]!.GetValue<string>();
                    lookups.Item(key.KeyId, outcome);
                    var matched = outcome == "match" ? result["match"]!["document"]!["video"]!["id"]!.GetValue<string>() : null;
                    if (item.Expected is not null ? matched != item.Expected : outcome != "missing")
                    {
                        Interlocked.Increment(ref wrongMatches);
                    }
                }
                await Pause(random, 0, 50, stop.Token);
            }
        }

        async Task Contribute(MemberClient contributor, int index)
        {
            var random = new Random(3000 + index);
            var hashCounter = (ulong)index << 40;
            string? lastHash = null;
            while (!stop.IsCancellationRequested)
            {
                var number = Interlocked.Increment(ref submissionCounter);
                object item;
                string? hash = null;
                var kind = "new";
                if (random.Next(6) == 0)
                {
                    // An edit of one of a few popular videos: members compete for the same record locks.
                    kind = "edit";
                    var videoId = editPool[random.Next(editPool.Length)];
                    var (recordStatus, recordBody) = await recorder.SendAsync("contribute:open", () => contributor.Http.GetAsync($"/api/web/records/{videoId}"));
                    if (recordStatus != HttpStatusCode.OK)
                    {
                        continue;
                    }
                    var record = JsonNode.Parse(recordBody)!.AsObject();
                    var document = record["document"]!.DeepClone().AsObject();
                    document["description"] = $"Load edit {number}.";
                    item = CatalogScenario.EditVideo(videoId, record["revision"]!.GetValue<int>(), document);
                }
                else
                {
                    // A new video by a known person and studio with a new file. Every tenth reuses this contributor's
                    // previous hash, so two pending submissions can claim one hash and only one may win.
                    hash = random.Next(10) == 0 && lastHash is not null ? lastHash : NewSubmissionHash(ref hashCounter, catalog);
                    lastHash = hash;
                    submissionHashes.TryAdd(hash, 0);
                    var document = new JsonObject
                    {
                        ["title"] = SubmissionTitle(random, number),
                        ["studioIds"] = new JsonArray(catalog.StudioIds[random.Next(catalog.StudioIds.Length)]),
                        ["credits"] = new JsonArray(new JsonObject { ["personId"] = catalog.PersonIds[random.Next(catalog.PersonIds.Length)], ["role"] = "Actor" }),
                        ["publishedOn"] = "2026-11-01",
                    };
                    if (random.Next(8) == 0)
                    {
                        var image = Testing.TestImages.Jpeg(240 + index, 135 + number % 97);
                        var (uploadStatus, uploadBody) = await recorder.SendAsync("contribute:upload", () => contributor.SendImageAsync(HttpMethod.Post, "/api/web/images?purpose=video", image));
                        if (uploadStatus == HttpStatusCode.Created || uploadStatus == HttpStatusCode.OK)
                        {
                            var imageId = JsonNode.Parse(uploadBody)!["id"]!.GetValue<string>();
                            document["imageIds"] = new JsonArray(imageId);
                            document["coverImageId"] = imageId;
                        }
                    }
                    item = new { @ref = "new-1", type = "video", action = "create", document, explanation = "A separate scene; load titles look alike.", versions = new[] { new { oshash = hash, width = 1920, height = 1080, durationSeconds = 1200.0 } } };
                }
                var (draftStatus, draftBody) = await recorder.SendAsync("contribute:draft", () => contributor.Http.PostAsJsonAsync("/api/web/contributions/drafts", new { items = new[] { item } }, MemberClient.Json));
                if (draftStatus != HttpStatusCode.Created && draftStatus != HttpStatusCode.OK)
                {
                    await Pause(random, 4000, 10000, stop.Token);
                    continue;
                }
                var draft = JsonNode.Parse(draftBody)!;
                var draftId = draft["id"]!.GetValue<Guid>();
                var version = draft["version"]!.GetValue<int>();
                var (previewStatus, previewBody) = await recorder.SendAsync("contribute:preview", () => contributor.Http.PostAsJsonAsync(
                    $"/api/web/contributions/drafts/{draftId}/preview", new { version }, MemberClient.Json));
                var preview = previewStatus == HttpStatusCode.OK ? JsonNode.Parse(previewBody) : null;
                var token = preview?["previewToken"]?.GetValue<string>();
                if (token is null)
                {
                    // A preview that names a lock or hash held by another open submission is a deliberate refusal.
                    submissions.Enqueue(new SubmissionTrace(null, kind, hash, Blocked: preview?["errors"]?.AsArray().Select(e => e!["code"]!.GetValue<string>()).ToArray() ?? []));
                    await recorder.SendAsync("contribute:discard", () => contributor.Http.DeleteAsync($"/api/web/contributions/drafts/{draftId}"));
                    await Pause(random, 4000, 10000, stop.Token);
                    continue;
                }
                var (submitStatus, submitBody) = await recorder.SendAsync("contribute:submit", () => contributor.Http.PostAsJsonAsync(
                    $"/api/web/contributions/drafts/{draftId}/submit", new { version, previewToken = token }, MemberClient.Json));
                if (submitStatus == HttpStatusCode.Created)
                {
                    submissions.Enqueue(new SubmissionTrace(JsonNode.Parse(submitBody)!["submissionId"]?.GetValue<Guid>(), kind, hash, []));
                }
                else
                {
                    await recorder.SendAsync("contribute:discard", () => contributor.Http.DeleteAsync($"/api/web/contributions/drafts/{draftId}"));
                }
                // A person preparing the next contribution: a few seconds, not a script's pace.
                await Pause(random, 4000, 10000, stop.Token);
            }
        }

        async Task Review(MemberClient reviewer, int index)
        {
            var random = new Random(4000 + index);
            while (!stop.IsCancellationRequested)
            {
                var (queueStatus, queueBody) = await recorder.SendAsync("review:queue", () => reviewer.Http.GetAsync("/api/web/review/submissions"));
                var items = queueStatus == HttpStatusCode.OK
                    ? JsonNode.Parse(queueBody)!["items"]!.AsArray().Where(i => i!["canDecide"]?.GetValue<bool>() != false).Take(5).ToList()
                    : [];
                if (items.Count == 0)
                {
                    await Pause(random, 1000, 2000, stop.Token);
                    continue;
                }
                // Reviewers often pick the same submission at the head of the queue: one decision wins.
                var chosen = items[random.Next(items.Count)]!;
                var id = chosen["id"]!.GetValue<Guid>();
                await recorder.SendAsync("review:open", () => reviewer.Http.GetAsync($"/api/web/review/submissions/{id}"));
                var (approveStatus, approveBody) = await recorder.SendAsync("review:approve", () => reviewer.Http.PostAsJsonAsync(
                    $"/api/web/review/submissions/{id}/approve", new { revision = chosen["revision"]!.GetValue<int>() }, MemberClient.Json));
                if (approveStatus == HttpStatusCode.OK)
                {
                    approvals.Enqueue((id, JsonNode.Parse(approveBody)!["recordIds"]?.Deserialize<Dictionary<string, string>>()));
                }
                else if (LoadRecorder.CodeOf(approveBody) is "hash_conflict" or "manual_decision_required")
                {
                    // The proposal can no longer be published as it stands; a reviewer rejects it with a reason.
                    var (rejectStatus, _) = await recorder.SendAsync("review:reject", () => reviewer.Http.PostAsJsonAsync(
                        $"/api/web/review/submissions/{id}/reject",
                        new { revision = chosen["revision"]!.GetValue<int>(), reason = "Another video already holds this file." }, MemberClient.Json));
                    if (rejectStatus == HttpStatusCode.OK)
                    {
                        Interlocked.Increment(ref rejections);
                    }
                }
                await Pause(random, 300, 1200, stop.Token);
            }
        }

        async Task SignIn(int index)
        {
            // Members arriving: a fresh browser signs in with the full password check, opens Home, and signs out.
            var random = new Random(5000 + index);
            var round = 0;
            while (!stop.IsCancellationRequested)
            {
                var username = readers[(index * 7 + round++) % readers.Count].Username;
                using var browser = share.NewMember();
                browser.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, $"10.30.{index}.{round % 250 + 1}");
                var (status, body) = await recorder.SendAsync("signin", () => browser.Http.PostAsJsonAsync("/api/web/session",
                    new { username, password = TestShare.PasswordFor(username) }, MemberClient.Json));
                if (status == HttpStatusCode.OK)
                {
                    browser.Adopt(JsonSerializer.Deserialize<SessionDto>(body, MemberClient.Json)!);
                    await recorder.SendAsync("home", () => browser.Http.GetAsync("/api/web/home"));
                    await recorder.SendAsync("signout", () => browser.Http.DeleteAsync("/api/web/session"));
                }
                await Pause(random, 1000, 3000, stop.Token);
            }
        }

        var load = Stopwatch.StartNew();
        var loops = new List<Task>();
        loops.AddRange(members.Select((m, i) => Task.Run(() => Browse(m.Client, i))));
        loops.AddRange(lookupKeys.Select((k, i) => Task.Run(() => Lookup(k, i))));
        loops.AddRange(contributors.Select((c, i) => Task.Run(() => Contribute(c, i))));
        loops.AddRange(moderators.Select((m, i) => Task.Run(() => Review(m, i))));
        loops.AddRange(Enumerable.Range(0, signInLoops).Select(i => Task.Run(() => SignIn(i))));
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        stop.Cancel();
        await Task.WhenAll(loops);
        load.Stop();
        await sampler;
        await clockTask;
        await connectionSampler;

        // 4. Measurements taken after the traffic, with the share idle.
        var totalsTimes = new List<double>();
        using (var scope = share.Services.CreateScope())
        {
            var statistics = scope.ServiceProvider.GetRequiredService<CommunityStatisticsService>();
            for (var i = 0; i < 30; i++)
            {
                var watch = Stopwatch.StartNew();
                await statistics.TotalsAsync(CancellationToken.None);
                totalsTimes.Add(watch.Elapsed.TotalMilliseconds);
            }
        }
        totalsTimes.Sort();
        var databaseBytes = await DatabaseSnapshot.ScalarAsync<long>(database, "SELECT pg_database_size(current_database())");
        var tableSizes = await QueryAsync(database, """
            SELECT c.relname, pg_total_relation_size(c.oid) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'r' ORDER BY 2 DESC LIMIT 8
            """, r => (r.GetString(0), r.GetInt64(1)));
        long storageBytes = 0, storageObjects = 0;
        await foreach (var objectInfo in images.Storage.ListAsync("", CancellationToken.None))
        {
            storageBytes += objectInfo.Size;
            storageObjects++;
        }
        var postgresVersion = await DatabaseSnapshot.ScalarAsync<string>(database, "SELECT version()");
        var postgresSettings = await DatabaseSnapshot.ScalarAsync<string>(database,
            "SELECT string_agg(name || '=' || setting, ', ' ORDER BY name) FROM pg_settings WHERE name IN ('max_connections', 'shared_buffers', 'fsync', 'synchronous_commit', 'work_mem')");

        var maxConnections = await DatabaseSnapshot.ScalarAsync<string>(database, "SHOW max_connections");
        string Stat(Func<ConnectionSample, long> pick) =>
            connectionSamples.IsEmpty ? "0 / 0" : string.Create(CultureInfo.InvariantCulture, $"{connectionSamples.Average(c => pick(c)):F1} / {connectionSamples.Max(pick)}");

        // 5. Invariants.
        var violations = new List<string>();
        // The server never holds more client connections than its pool allows, whatever its parallel workers add.
        if (!connectionSamples.IsEmpty && connectionSamples.Max(c => c.Server) > poolLimit)
        {
            violations.Add($"The server held {connectionSamples.Max(c => c.Server)} PostgreSQL connections against a pool of {poolLimit}.");
        }
        async Task Expect(string description, string sql, long expected = 0)
        {
            var actual = await DatabaseSnapshot.ScalarAsync<long>(database, sql);
            if (actual != expected)
            {
                violations.Add($"{description}: {actual}, expected {expected}");
            }
        }
        if (wrongMatches > 0)
        {
            violations.Add($"lookups that answered a wrong video or a match for an unknown hash: {wrongMatches}");
        }
        await Expect("OSHashes live on more than one version",
            "SELECT count(*) FROM (SELECT hash FROM hash_associations WHERE state = 'live' GROUP BY algorithm, hash HAVING count(*) > 1) d");
        await Expect("live associations of a version that is not published", """
            SELECT count(*) FROM hash_associations a JOIN video_versions v ON v.video_id = a.video_id AND v.id = a.version_id
            WHERE a.state = 'live' AND v.state <> 'published'
            """);
        await Expect("approved submissions without a published revision",
            "SELECT count(*) FROM submissions s WHERE s.status = 'approved' AND NOT EXISTS (SELECT 1 FROM record_revisions r WHERE r.submission_id = s.id)");
        await Expect("published revisions of submissions that are not approved",
            "SELECT count(*) FROM record_revisions r JOIN submissions s ON s.id = r.submission_id WHERE s.status <> 'approved'");
        await Expect("published records without their current revision or primary name", """
            SELECT count(*) FROM records r WHERE r.state = 'published' AND (
                NOT EXISTS (SELECT 1 FROM record_revisions v WHERE v.record_id = r.id AND v.revision = r.revision)
                OR NOT EXISTS (SELECT 1 FROM record_names n WHERE n.record_id = r.id AND n.position = 0))
            """);
        await Expect("locks held by decided submissions",
            "SELECT count(*) FROM record_locks l JOIN submissions s ON s.id = l.submission_id WHERE s.status <> 'pending'");
        await Expect("pending edit submissions without their lock", """
            SELECT count(*) FROM submissions s JOIN submission_revisions r ON r.submission_id = s.id AND r.revision = s.current_revision
            CROSS JOIN LATERAL jsonb_array_elements(r.proposal -> 'items') i
            WHERE s.status = 'pending' AND i ->> 'action' = 'edit' AND NOT EXISTS (SELECT 1 FROM record_locks l WHERE l.record_id = i ->> 'ref' AND l.submission_id = s.id)
            """);
        var approvedHashes = submissions.Where(s => s.Id is not null && s.Hash is not null).ToDictionary(s => s.Id!.Value, s => s.Hash!);
        foreach (var (submission, recordIds) in approvals)
        {
            if (approvedHashes.TryGetValue(submission, out var hash) && recordIds?.GetValueOrDefault("new-1") is { } videoId)
            {
                var live = await DatabaseSnapshot.ScalarAsync<string?>(database,
                    $"SELECT video_id FROM hash_associations WHERE state = 'live' AND hash = '{hash}'");
                if (live != videoId)
                {
                    violations.Add("an approved new video does not hold the live association of its hash");
                }
            }
        }
        // Counters: every lookup request costs one on the member's single counter and appears once in the statistics.
        await WaitForUsageAsync(database, lookups.TotalRequests);
        foreach (var (member, keyId, _) in lookupKeys)
        {
            var allowance = await DatabaseSnapshot.ScalarAsync<int>(database, $"SELECT requests FROM api_request_allowance WHERE member_id = '{member}'");
            var usage = await QueryAsync(database,
                $"SELECT requests, hash_checks, matches, misses FROM api_usage_daily WHERE api_key_id = '{keyId}'",
                r => (Requests: r.GetInt64(0), Checks: r.GetInt64(1), Matches: r.GetInt64(2), Misses: r.GetInt64(3)));
            var sent = lookups.For(keyId);
            if (allowance != sent.Requests)
            {
                violations.Add($"daily allowance of a lookup member: {allowance}, requests sent {sent.Requests}");
            }
            if (usage.Count != 1 || usage[0] != (sent.Requests, sent.Checks, sent.Matches, sent.Misses))
            {
                violations.Add($"usage of a lookup key: {string.Join(";", usage)}, sent {sent}");
            }
        }
        var totals = (await QueryAsync(database,
            "SELECT sum(source_requests), sum(hash_checks), sum(matches), sum(misses) FROM api_usage_totals_daily",
            r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)))).Single();
        if (totals != (lookups.TotalRequests, lookups.TotalChecks, lookups.TotalMatches, lookups.TotalMisses))
        {
            violations.Add($"share usage totals {totals} differ from the requests sent");
        }

        // No unknown hash is retained anywhere in the database, and no credential or unknown hash reaches the log.
        var stored = await QueryAsync(database, """
            SELECT hash FROM hash_associations UNION SELECT hash FROM hash_blocks
            """, r => r.GetString(0));
        if (stored.Any(unknownSent.ContainsKey))
        {
            violations.Add("an unknown lookup hash was stored in the database");
        }
        if (logScan.UnknownHashHits > 0)
        {
            violations.Add($"unknown lookup hashes appear in the server log: {logScan.UnknownHashHits} entries");
        }
        if (logScan.CredentialHits > 0)
        {
            violations.Add($"credentials appear in the server log: {logScan.CredentialHits} entries");
        }

        // 6. The report: measurements only. It names no hash, key, member, or address.
        var after = await HostSnapshotAsync();
        var inFlight = recorder.InFlightSamples.ToList();
        var unexpected = recorder.Unexpected.ToList();
        var submitted = submissions.Count(s => s.Id is not null);
        var invariantLines = new[]
        {
            "no duplicate or wrong match", "no live association of an unpublished version", "no partial publication",
            "no stranded or missing lock", "allowance, per-key usage, and share totals equal the requests sent",
            "no unknown hash stored or logged", "no credential logged",
        };
        report.AppendLine(CultureInfo.InvariantCulture, $"# M6-08 load run {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC");
        report.AppendLine();
        report.AppendLine("## Hardware and versions");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"- CPU: {before.Cpu}, {Environment.ProcessorCount} logical cores visible to the test process");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Memory: {before.MemoryGiB:F1} GiB physical; Docker: {before.Docker}");
        report.AppendLine(CultureInfo.InvariantCulture, $"- OS: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}; {RuntimeInformation.FrameworkDescription}");
        report.AppendLine(CultureInfo.InvariantCulture, $"- PostgreSQL: {postgresVersion} ({postgresSettings})");
        report.AppendLine(CultureInfo.InvariantCulture, $"- PostgreSQL shared memory (/dev/shm): {long.Parse(sharedMemory, CultureInfo.InvariantCulture) / 1024} MiB, as deploy/compose.yaml sets it");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Server: in process (ASP.NET Core test host, {(Debugger.IsAttached ? "debugger" : "no debugger")}, {AssemblyConfiguration()} build), database connection pool {share.Services.GetRequiredService<Metashare.Server.Hosting.MetashareOptions>().DatabaseMaxConnections}");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Host load average before / after: {before.Load} / {after.Load}");
        report.AppendLine();
        report.AppendLine("## Scenario");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"- Catalog: {catalog.VideoIds.Length:N0} published videos, {catalog.Versions:N0} file versions and OSHashes, {catalog.PersonIds.Length:N0} people ({catalog.PersonAliases.Length:N0} with an alias), {catalog.StudioIds.Length:N0} studios, {catalog.TagIds.Length:N0} tags, {catalog.Links:N0} links, {catalog.Names:N0} names; written in {catalog.Duration.TotalSeconds:F1} s");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Traffic for {load.Elapsed.TotalSeconds:F0} s: {members.Count} signed-in sessions browsing (think time 100 to 500 ms), {lookupKeys.Count} API clients sending batches of 100 hashes (about one third misses), {contributors.Count} contributors submitting, {moderators.Count} moderators approving, {signInLoops} browsers signing in and out one to three seconds apart");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Contributions: {submissions.Count} attempts, {submitted} submitted, {submissions.Count(s => s.Id is null)} refused at preview ({string.Join(", ", submissions.SelectMany(s => s.Blocked).GroupBy(c => c).Select(g => $"{g.Key} {g.Count()}"))}), {approvals.Count} approved, {rejections} rejected after a lost hash race");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Lookups: {lookups.TotalRequests:N0} batch requests, {lookups.TotalChecks:N0} hash checks, {lookups.TotalMatches:N0} matches, {lookups.TotalMisses:N0} misses");
        report.AppendLine();
        report.AppendLine("## Concurrency");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"- Requests in flight: mean {(inFlight.Count == 0 ? 0 : inFlight.Average()):F1}, max {recorder.MaxInFlight}; {recorder.Samples.Count:N0} requests in total ({recorder.Samples.Count / load.Elapsed.TotalSeconds:F0} per second)");
        report.AppendLine(CultureInfo.InvariantCulture, $"- PostgreSQL backends, sampled each second (mean / max): server connections {Stat(c => c.Server)} (pool limit {poolLimit}); parallel workers of server queries {Stat(c => c.Workers)}; test harness connections {Stat(c => c.Harness)}; all client connections {Stat(c => c.AllClients)} (max_connections {maxConnections})");
        report.AppendLine();
        report.AppendLine("## Latency of successful requests");
        report.AppendLine();
        report.AppendLine(recorder.LatencyTable(load.Elapsed));
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"Community totals alone (the Home query of decision 0027), 30 calls on the idle share: median {LoadRecorder.Percentile(totalsTimes, 50):F1} ms, p95 {LoadRecorder.Percentile(totalsTimes, 95):F1} ms.");
        report.AppendLine();
        report.AppendLine("## Outcomes by status");
        report.AppendLine();
        report.AppendLine(recorder.OutcomeTable());
        report.AppendLine();
        report.AppendLine("## Storage");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"- Database: {databaseBytes / 1048576.0:F0} MiB. Largest tables: {string.Join(", ", tableSizes.Select(t => $"{t.Item1} {t.Item2 / 1048576.0:F0} MiB"))}");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Server log at the production levels: {logScan.Entries:N0} entries, {logScan.Characters / 1048576.0:F1} MiB, scanned entry by entry");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Object storage: {storageObjects} objects, {storageBytes / 1024.0:F0} KiB (images uploaded during the run, with thumbnails)");
        report.AppendLine();
        report.AppendLine("## Warnings and errors in the server log");
        report.AppendLine();
        report.AppendLine(logScan.Problems.Count == 0 ? "None." : string.Join('\n', logScan.Problems.OrderByDescending(p => p.Value).Select(p => $"- {p.Value} × {p.Key}")));
        report.AppendLine();
        report.AppendLine("## Invariants");
        report.AppendLine();
        foreach (var line in invariantLines)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"- {line}");
        }
        report.AppendLine(violations.Count == 0 ? "\nAll held." : "\nViolated:\n" + string.Join('\n', violations.Select(v => $"- {v}")));
        report.AppendLine(unexpected.Count == 0 ? "\nNo response outside success and deliberate refusals."
            : $"\n{unexpected.Count} responses outside success and deliberate refusals.");

        var text = report.ToString();
        output.WriteLine(text);
        var reportPath = Environment.GetEnvironmentVariable("METASHARE_LOAD_REPORT")
            ?? Path.Combine(Path.GetTempPath(), $"metashare-load-report-{DateTime.UtcNow:yyyyMMddHHmmss}.md");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        await File.WriteAllTextAsync(reportPath, text);
        output.WriteLine($"Report: {reportPath}");

        Assert.True(violations.Count == 0, "Invariants violated:\n" + string.Join('\n', violations));
        Assert.True(unexpected.Count == 0, "Unexpected responses: " + string.Join(", ",
            unexpected.GroupBy(s => (s.Operation, s.Status, s.Code)).Select(g => $"{g.Key.Operation} {g.Key.Status} {g.Key.Code} x{g.Count()}")));
        Assert.True(approvals.Count > 0 && submitted > 0 && lookups.TotalRequests > 0, "The scenario produced no reviews or lookups.");
    }

    private sealed record SubmissionTrace(Guid? Id, string Kind, string? Hash, string[] Blocked);

    private sealed class LookupTally
    {
        private readonly ConcurrentDictionary<string, long[]> _byKey = new(StringComparer.Ordinal);

        private long[] Of(string key) => _byKey.GetOrAdd(key, _ => new long[4]);

        public void Request(string key) => Interlocked.Increment(ref Of(key)[0]);

        public void Item(string key, string outcome)
        {
            var counts = Of(key);
            Interlocked.Increment(ref counts[1]);
            if (outcome == "match")
            {
                Interlocked.Increment(ref counts[2]);
            }
            else if (outcome == "missing")
            {
                Interlocked.Increment(ref counts[3]);
            }
        }

        public (long Requests, long Checks, long Matches, long Misses) For(string key)
        {
            var c = Of(key);
            return (c[0], c[1], c[2], c[3]);
        }

        public long TotalRequests => _byKey.Values.Sum(c => c[0]);

        public long TotalChecks => _byKey.Values.Sum(c => c[1]);

        public long TotalMatches => _byKey.Values.Sum(c => c[2]);

        public long TotalMisses => _byKey.Values.Sum(c => c[3]);
    }

    private sealed record HostSnapshot(string Cpu, double MemoryGiB, string Docker, string Load);

    private static async Task<HostSnapshot> HostSnapshotAsync()
    {
        var cpu = OperatingSystem.IsMacOS() ? await RunAsync("sysctl", "-n", "machdep.cpu.brand_string")
            : (File.Exists("/proc/cpuinfo") ? File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2)[1].Trim() : null);
        var load = OperatingSystem.IsMacOS() ? (await RunAsync("sysctl", "-n", "vm.loadavg"))?.Trim('{', '}', ' ')
            : (File.Exists("/proc/loadavg") ? string.Join(' ', File.ReadAllText("/proc/loadavg").Split(' ').Take(3)) : null);
        var docker = await RunAsync("docker", "info", "--format", "{{.ServerVersion}}, {{.OperatingSystem}}, {{.NCPU}} CPUs, {{.MemTotal}} bytes");
        if (docker is not null && Regex.Match(docker, @"(\d+) bytes") is { Success: true } bytes)
        {
            docker = docker.Replace(bytes.Value, $"{long.Parse(bytes.Groups[1].Value, CultureInfo.InvariantCulture) / 1073741824.0:F1} GiB", StringComparison.Ordinal);
        }
        return new HostSnapshot(cpu ?? "unknown", GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0, docker ?? "unknown", load ?? "unknown");
    }

    private static async Task<string?> RunAsync(string file, params string[] args)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true });
            if (process is null)
            {
                return null;
            }
            var text = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            return process.ExitCode == 0 ? text.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string AssemblyConfiguration() =>
        typeof(Metashare.Server.Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyConfigurationAttribute), false)
            .OfType<System.Reflection.AssemblyConfigurationAttribute>().FirstOrDefault()?.Configuration ?? "unknown";

    private static async Task<List<T>> QueryAsync<T>(TestDatabase database, string sql, Func<NpgsqlDataReader, T> read)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync())
        {
            rows.Add(read(reader));
        }
        return rows;
    }

    /// <summary>Usage is recorded after each response; waits until the share's totals have caught up.</summary>
    private static async Task WaitForUsageAsync(TestDatabase database, long requests)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (await DatabaseSnapshot.ScalarAsync<long>(database, "SELECT coalesce(sum(source_requests), 0)::bigint FROM api_usage_totals_daily") >= requests)
            {
                return;
            }
            await Task.Delay(200);
        }
    }

    private static T Pick<T>(Random random, IReadOnlyList<T> items) => items[random.Next(items.Count)];

    private static async Task Pause(Random random, int minimum, int maximum, CancellationToken stop)
    {
        try
        {
            await Task.Delay(random.Next(minimum, maximum + 1), stop);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static readonly string[] SubmissionWords =
    [
        "Arrival", "Ballad", "Cascade", "Daybreak", "Embers", "Fable", "Gallery", "Heirloom", "Interlude", "Jubilee",
        "Keepsake", "Lullaby", "Mosaic", "Nocturne", "Overture", "Prism", "Quartet", "Riverside", "Serenade", "Tapestry",
        "Undertow", "Voyage", "Whisper", "Zenith", "Aurora", "Breakwater", "Citadel", "Driftwood", "Equinox", "Foxglove",
    ];

    /// <summary>A new, varied title like a member's own: three words that rarely repeat, and a number.</summary>
    private static string SubmissionTitle(Random random, int number) =>
        $"{Pick(random, SubmissionWords)} {Pick(random, SubmissionWords).ToLowerInvariant()} {Pick(random, SubmissionWords).ToLowerInvariant()} no. {number}";

    /// <summary>Two words of a generated title, as a member would type them.</summary>
    private static string TitleQuery(Random random, GeneratedCatalog catalog)
    {
        var words = catalog.VideoTitles[random.Next(catalog.VideoTitles.Length)].Split(' ');
        return words.Length < 2 ? words[0] : $"{words[0]} {words[1]}";
    }

    /// <summary>A minor typo: one letter dropped, swapped with its neighbour, or replaced.</summary>
    private static string Typo(Random random, string name)
    {
        var chars = name.ToCharArray().ToList();
        var at = random.Next(1, Math.Max(2, chars.Count - 1));
        switch (random.Next(3))
        {
            case 0:
                chars.RemoveAt(at);
                break;
            case 1 when at + 1 < chars.Count:
                (chars[at], chars[at + 1]) = (chars[at + 1], chars[at]);
                break;
            default:
                chars[at] = chars[at] == 'e' ? 'a' : 'e';
                break;
        }
        return new string([.. chars]);
    }

    private static string NewSubmissionHash(ref ulong counter, GeneratedCatalog catalog)
    {
        while (true)
        {
            var z = ++counter * 0xD1B54A32D192ED03UL;
            z = (z ^ (z >> 29)) * 0xBF58476D1CE4E5B9UL;
            var hash = (z ^ (z >> 32)).ToString("x16", CultureInfo.InvariantCulture);
            if (!catalog.VideoByHash.ContainsKey(hash))
            {
                return hash;
            }
        }
    }
}

/// <summary>One sample of PostgreSQL backends during the load: server client connections, parallel workers of server
/// queries, the test's own connections, and all client connections.</summary>
internal sealed record ConnectionSample(long Server, long Workers, long Harness, long AllClients);
