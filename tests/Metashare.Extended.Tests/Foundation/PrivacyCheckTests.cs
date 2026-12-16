using Metashare.Core.ApiKeys;
using Metashare.Extended.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit.Sdk;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>
/// The privacy assertion itself: it can neither raise a false alarm on a value that can occur by chance nor print the
/// value it found. M1-08 once failed because it searched for <c>key.Split('_')[2]</c>, which is a fragment or the empty
/// string whenever the base64url secret contains or starts with '_' (about 1 key in 64 starts with it).
/// </summary>
public sealed class PrivacyCheckTests
{
    // A key ID and a secret of the generated shape (16 lowercase characters, 43 base64url characters), with the secret
    // starting with '_' and containing '-' and '_' later on. Synthetic, never a real credential.
    private const string KeyId = "k3y1d0000000test";
    private const string SecretStartingWithUnderscore = "_Q2xpZW50U2VjcmV0-Rm9yX1Rlc3Rz_T25seQ0000AB";

    [Fact]
    public void A_key_secret_that_starts_with_an_underscore_is_parsed_whole_and_a_split_fragment_is_refused()
    {
        var key = $"{ApiKeyToken.Prefix}{KeyId}_{SecretStartingWithUnderscore}";
        Assert.Equal(43, SecretStartingWithUnderscore.Length);
        Assert.True(ApiKeyToken.TryParse(key, out var token));
        Assert.Equal(KeyId, token.KeyId);
        Assert.Equal(SecretStartingWithUnderscore, token.Secret);

        // The earlier extraction gave the empty string, which every text "contains".
        var fragment = key.Split('_')[2];
        Assert.Equal("", fragment);
        Assert.Contains(fragment, "any log text", StringComparison.Ordinal);

        // The check refuses such values instead of raising a false alarm, and its message does not repeat them.
        var empty = Assert.Throws<ArgumentException>(() => new PrivacyCheck().Value("key secret", fragment));
        Assert.Contains("\"key secret\" has 0 characters", empty.Message, StringComparison.Ordinal);
        var shortValue = Assert.Throws<ArgumentException>(() => new PrivacyCheck().Value("key secret", "Q2xpZW"));
        Assert.DoesNotContain("Q2xpZW", shortValue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_whole_secret_absent_from_a_log_full_of_base64url_text_passes()
    {
        var logs = LogWith(log =>
        {
            log.LogInformation("{Method} {Route} responded {StatusCode} in {ElapsedMs:0} ms", "POST", "/api/v1/lookup", 404, 3);
            log.LogDebug("Executed DbCommand ({Elapsed}ms) [Parameters=[@__keyId_0='?' (DbType = String)]] SELECT a.id, a.secret_hash FROM api_keys AS a", 2);
            log.LogDebug("Antiforgery token _Q2xp Rm9yX1Rlc3Rz T25seQ and other base64url-looking text _-_");
        });
        Assert.True(ApiKeyToken.TryParse($"{ApiKeyToken.Prefix}{KeyId}_{SecretStartingWithUnderscore}", out var token));

        new PrivacyCheck()
            .Value("full key", token.ToString())
            .Value("key secret", token.Secret)
            .Log("server log with exception traces", logs)
            .AssertAbsent();
    }

    [Fact]
    public void A_failure_names_the_kind_surface_category_and_template_without_printing_any_private_value()
    {
        var unknown = PacanidoFixture.NewUnknownOsHash();
        var path = "/home/rhea/Videos/private/holiday-2026-0a1b2c3d.mp4";
        var key = $"{ApiKeyToken.Prefix}{KeyId}_{SecretStartingWithUnderscore}";
        Assert.True(ApiKeyToken.TryParse(key, out var token));
        var logs = LogWith(log =>
        {
            log.LogInformation("{Method} {Route} responded {StatusCode} in {ElapsedMs:0} ms", "POST", "/api/v1/lookup", 401, 3);
            // A leak through a structured value, with the unknown hash and the path in the same entry.
            log.LogWarning(new InvalidOperationException($"Rejected {path} for {unknown}"), "Rejected credential {Authorization}", $"Bearer {key}");
        });

        var failure = Assert.Throws<FailException>(() => new PrivacyCheck()
            .UnknownHashes([unknown])
            .Value("full key", key)
            .Value("key secret", token.Secret)
            .Value("private path", path)
            .Value("file name marker", "holiday-2026-0a1b2c3d")
            .Log("server log with exception traces", logs)
            .Surface("error responses", "{\"code\":\"invalid_key\"}")
            .AssertAbsent());

        var message = failure.Message;
        Assert.StartsWith("An unknown lookup hash appeared in the server log with exception traces.", message, StringComparison.Ordinal);
        Assert.Contains("The full key appeared in the server log with exception traces: Warning entry of " + typeof(PrivacyCheckTests).FullName, message, StringComparison.Ordinal);
        Assert.Contains("The key secret appeared", message, StringComparison.Ordinal);
        Assert.Contains("The private path appeared", message, StringComparison.Ordinal);
        Assert.Contains("template \"Rejected credential {Authorization}\"", message, StringComparison.Ordinal);
        Assert.Contains("Bearer [full key]", message, StringComparison.Ordinal);
        Assert.Contains("[private path]", message, StringComparison.Ordinal);
        Assert.DoesNotContain("error responses", message, StringComparison.Ordinal);
        foreach (var value in new[] { unknown, key, token.Secret, path, "holiday-2026", "/home/rhea" })
        {
            Assert.DoesNotContain(value, message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Redaction_also_hides_partial_values_that_were_not_registered()
    {
        var check = new PrivacyCheck().Value("key secret", SecretStartingWithUnderscore);
        var partial = SecretStartingWithUnderscore[..30];
        var redacted = check.Redact($"prefix {partial} hash 0123456789abcdef0123 path /home/rhea/x.mp4 route /api/v1/lookup end");
        Assert.DoesNotContain(partial, redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("0123456789abcdef", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("/home/rhea", redacted, StringComparison.Ordinal);
        Assert.Contains("/api/v1/lookup", redacted, StringComparison.Ordinal);
    }

    private static LogCapture LogWith(Action<ILogger> write)
    {
        var logs = new LogCapture();
        using (var factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs)))
        {
            write(factory.CreateLogger<PrivacyCheckTests>());
        }
        return logs;
    }
}
