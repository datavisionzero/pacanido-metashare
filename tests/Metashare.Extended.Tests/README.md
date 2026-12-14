# Extended tests

These tests run the real server in process against PostgreSQL and act only through the HTTP surfaces and the CLI, the way members and operators do. They need Docker and nothing else. Run them with `scripts/extended-tests.sh integration` from the repository root. CI runs them only in the nightly workflow.

## How a test is set up

- **One PostgreSQL container per run.** `PostgresFixture` is an xUnit assembly fixture. Take it as a constructor parameter. It starts `postgres:18-alpine` once with durability turned off.
- **One fresh share per test.** `await using var share = await TestShare.StartAsync(postgres);` creates an empty database, starts the server through `WebApplicationFactory`, and applies the migrations. Tests run in parallel because nothing is shared between shares.
- **A fake clock.** `share.Clock` is a `FakeTimeProvider` starting at `TestShare.Epoch`. Move time with `share.Clock.Advance(...)`. The background worker is off. Run due scheduled actions with `await share.RunDueActionsAsync()`.
- **Configuration.** `TestShare.DefaultSetupCode` is configured unless `TestShareOptions.SetupCode` is null, in which case the server generates one. `TestShareOptions.Settings` adds `METASHARE_*` keys without the prefix. `TestShareOptions.ConfigureServices` adds services, such as a test `IScheduledActionHandler`.

## Members and keys

Each synthetic member gets their own browser with `share.NewMember()`: a separate cookie jar, and the `X-Metashare-CSRF` header on unsafe requests once a session exists. The helpers in `ShareScenario` cover the common steps.

```csharp
await using var share = await TestShare.StartAsync(postgres);
var admin = await share.CompleteSetupAsync();                    // web wizard, then signed in
var reader = await share.AddMemberAsync(admin, "reader", "rhea"); // invite and register
var key = await reader.CreateApiKeyAsync("Library");              // Read only by default
using var api = share.NewApiClient(key.Secret);                   // base address https://share.test/api/
var discovery = await MemberClient.Read<CapabilitiesDto>(await api.GetAsync("v1/capabilities"));
```

- `member.GetAsync<T>`, `PostAsync<T>`, and `SendAsync` call `/api/web`. `FailAsync(method, path, body, status)` asserts the status and returns the error body.
- Every member uses the password `TestShare.PasswordFor(username)` unless the test chooses another.
- `member.SendCsrfToken = false` sends unsafe requests without the forgery token.
- Response records in `Infrastructure/WebApi.cs` mirror the documented API, so a renamed field fails a test.

## Operators and the database

- `await share.RunCliAsync(["setup", "init", ...], standardInput)` runs a CLI command in process with the server's configuration and clock. `status` reaches the in-process server.
- `await share.RestartAsync()` stops the server and starts a new one on the same database, like a container restart. Create new member clients afterward because the old ones belong to the stopped server.
- `DatabaseSnapshot.TakeAsync(share.Database)` returns stored accounts, settings, setup state, and profiles as comparable lines, to prove that an action changed nothing. `DatabaseSnapshot.ScalarAsync<T>` runs a single query.
- `share.QueryAsync(db => ...)` runs EF Core queries with a fresh context.

## Acceptance cases

Mark each test that proves an acceptance case with its ID, so the verification record can name it and the case can run alone.

```csharp
[Fact]
[Trait("Case", "M1-03")]
public async Task Draft_stays_private_until_submitted() { ... }
```

Run one case with `scripts/extended-tests.sh integration -- --filter "Case=M1-03"`. Put case tests in `Cases/` and tests of shared infrastructure in `Foundation/`.

Keep credentials, personal data, and lookup hashes out of test names, assertions messages, and logs. Use the synthetic names and the example domains `example.org` and `share.test`.
