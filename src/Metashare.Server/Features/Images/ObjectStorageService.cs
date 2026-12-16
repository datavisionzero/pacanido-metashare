using System.Text;
using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>
/// The outcome of the latest storage operations in this process, for the administration dashboard. Any operation that
/// reaches the provider counts as a success; a network failure, a timeout, or a server error counts as a failure.
/// </summary>
public sealed class ObjectStorageHealth(TimeProvider clock)
{
    private readonly Lock _lock = new();
    private DateTimeOffset? _lastSuccess;
    private DateTimeOffset? _lastFailure;
    private string? _lastError;
    private bool _failing;

    public void Succeeded()
    {
        lock (_lock)
        {
            _lastSuccess = clock.GetUtcNow();
            _failing = false;
        }
    }

    public void Failed(string code)
    {
        lock (_lock)
        {
            _lastFailure = clock.GetUtcNow();
            _lastError = code;
            _failing = true;
        }
    }

    public (DateTimeOffset? LastSuccess, DateTimeOffset? LastFailure, string? LastError) Snapshot()
    {
        lock (_lock)
        {
            return (_lastSuccess, _lastFailure, _lastError);
        }
    }

    /// <summary>Whether the latest outcome was a failure.</summary>
    public bool IsFailing
    {
        get
        {
            lock (_lock)
            {
                return _failing;
            }
        }
    }
}

/// <summary>
/// Whether the configured connection is verified: the digest of the current configuration matches the digest stored
/// by the last successful verification. The value is cached and refreshed at startup and after each verification, so
/// settings rules can read it synchronously.
/// </summary>
public sealed class ObjectStorageVerification(ObjectStorageConfiguration configuration)
{
    private volatile string? _verifiedFingerprint;

    public bool IsVerified => configuration.Options is { } options && _verifiedFingerprint == options.Fingerprint;

    public void Remember(string? fingerprint) => _verifiedFingerprint = fingerprint;

    public async Task LoadAsync(MetashareDbContext db, CancellationToken cancellationToken) =>
        _verifiedFingerprint = await db.Set<ObjectStorageStateEntity>().AsNoTracking()
            .Where(s => s.Id == 1).Select(s => s.Fingerprint).SingleOrDefaultAsync(cancellationToken);
}

/// <summary>Loads the verification state at startup, for example after a restore.</summary>
public sealed class ObjectStorageStartupTask(MetashareDbContext db, ObjectStorageVerification verification) : IStartupTask
{
    public Task RunAsync(CancellationToken cancellationToken) => verification.LoadAsync(db, cancellationToken);
}

/// <summary>
/// The connection as Administrators see it. It names the endpoint host, bucket, and region but never a credential.
/// <c>state</c> is <c>not_configured</c>, <c>unverified</c>, <c>available</c>, or <c>unreachable</c>.
/// </summary>
public sealed record ObjectStorageStatusView(
    bool Configured,
    string State,
    string? Endpoint,
    string? Bucket,
    string? Region,
    bool? PathStyle,
    bool Verified,
    DateTimeOffset? VerifiedAt,
    string? LastError,
    DateTimeOffset? LastFailureAt,
    DateTimeOffset? LastSuccessAt,
    bool ArtworkEnabled,
    bool ProfilePicturesEnabled,
    ImageStorageUsage Usage);

/// <summary>Stored optimized files and their bytes, thumbnails included.</summary>
public sealed record ImageStorageUsage(int Files, long Bytes);

/// <summary>
/// The result of a connection test. On failure <c>step</c> names the operation (<c>put</c>, <c>head</c>, <c>get</c>,
/// <c>list</c>, <c>anonymous_read</c>, <c>delete</c>) and <c>error</c> the provider's error code.
/// </summary>
public sealed record StorageVerificationResult(bool Verified, string? Step = null, string? Error = null, string? Message = null);

/// <summary>
/// Administration of the object storage connection: its status for the dashboard and the connection test that
/// artwork and profile pictures need. The test writes, inspects, reads, lists, and deletes one probe object under
/// <c>metashare-verification/</c>, and requires that an unsigned read of it fails, so a public bucket never verifies.
/// </summary>
public sealed class ObjectStorageService(
    MetashareDbContext db,
    ObjectStorageConfiguration configuration,
    ObjectStorageVerification verification,
    ObjectStorageHealth health,
    IServiceProvider services,
    ShareSettingsStore settings,
    AuditLog audit,
    TimeProvider clock)
{
    public const string VerifiedAction = AuditActions.ObjectStorageVerified;
    public const string VerificationFailedAction = AuditActions.ObjectStorageVerificationFailed;

    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    public async Task<ObjectStorageStatusView> GetStatusAsync(Actor actor, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var snapshot = await settings.GetAsync(cancellationToken);
        var usage = await UsageAsync(cancellationToken);
        var state = await db.Set<ObjectStorageStateEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1, cancellationToken);
        if (configuration.Options is not { } options)
        {
            return new ObjectStorageStatusView(false, "not_configured", null, null, null, null, false, null, null, null, null,
                snapshot.Get(ShareSettings.ArtworkEnabled), snapshot.Get(ShareSettings.ProfilePicturesEnabled), usage);
        }
        // A quick live probe, so the dashboard reflects the storage now rather than the last upload.
        await ProbeAsync(cancellationToken);
        var verified = state is not null && state.Fingerprint == options.Fingerprint;
        var (success, failure, error) = health.Snapshot();
        var status = health.IsFailing ? "unreachable" : verified ? "available" : "unverified";
        return new ObjectStorageStatusView(true, status, options.Endpoint.Authority, options.Bucket, options.Region, options.PathStyle,
            verified, verified ? state!.VerifiedAt : null, error, failure, success,
            snapshot.Get(ShareSettings.ArtworkEnabled), snapshot.Get(ShareSettings.ProfilePicturesEnabled), usage);
    }

    /// <summary>Runs the connection test and records the outcome. A failed test withdraws an earlier verification.</summary>
    public async Task<StorageVerificationResult> VerifyAsync(Actor actor, CancellationToken cancellationToken)
    {
        Authorize(actor);
        if (configuration.Options is not { } options)
        {
            throw NotConfigured();
        }
        var result = await RunTestAsync(cancellationToken);
        var auditActor = AuditActor.From(actor);
        if (result.Verified)
        {
            await RecordAsync(options.Fingerprint, actor.MemberId, cancellationToken);
            audit.Administration(VerifiedAction, auditActor, "object_storage", "connection");
            if (await OfferProfilePicturesAsync(actor.MemberId, cancellationToken))
            {
                audit.Administration(AuditActions.SettingChanged, auditActor, "setting", ShareSettings.ProfilePicturesEnabled.Key,
                    [new AuditChange(ShareSettings.ProfilePicturesEnabled.Key, System.Text.Json.Nodes.JsonValue.Create(false), System.Text.Json.Nodes.JsonValue.Create(true))]);
            }
        }
        else
        {
            await db.Set<ObjectStorageStateEntity>().Where(s => s.Id == 1).ExecuteDeleteAsync(cancellationToken);
            verification.Remember(null);
            audit.Administration(VerificationFailedAction, auditActor, "object_storage", "connection",
                details: new { step = result.Step, error = result.Error }, outcome: AuditOutcomes.Failure);
        }
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// Verifies the connection without an Administrator, for guided and unattended setup, which enable artwork when a
    /// verified connection exists. Returns whether it is verified now.
    /// </summary>
    public async Task<bool> EnsureVerifiedForSetupAsync(CancellationToken cancellationToken)
    {
        if (configuration.Options is not { } options)
        {
            return false;
        }
        if (verification.IsVerified)
        {
            return true;
        }
        var result = await RunTestAsync(cancellationToken);
        if (result.Verified)
        {
            await RecordAsync(options.Fingerprint, null, cancellationToken);
        }
        return result.Verified;
    }

    /// <summary>
    /// Makes profile pictures available once a connection verifies after setup, the same way setup does when storage
    /// verifies there (vision: profile pictures are available whenever the connection is verified, independent of the
    /// artwork policy). An Administrator's own choice wins: the switch is turned on only while it still holds the value
    /// setup wrote. Setup writes every setting in one statement batch with one timestamp and no migration writes
    /// settings, so the oldest <c>updated_at</c> is setup's; a later one means an Administrator (or this offer) has
    /// written the switch since. A share set up before the setting existed has no row, so nobody has chosen yet. The
    /// conditional update rechecks the row in PostgreSQL, so a concurrent settings change is never overwritten.
    /// Returns whether pictures were switched on.
    /// </summary>
    private async Task<bool> OfferProfilePicturesAsync(Guid? memberId, CancellationToken cancellationToken)
    {
        var key = ShareSettings.ProfilePicturesEnabled.Key;
        var now = clock.GetUtcNow();
        var changed = await db.Database.ExecuteSqlAsync($"""
            UPDATE share_settings s SET value = 'true'::jsonb, updated_at = {now}, updated_by = {memberId}
            WHERE s.key = {key} AND s.value = 'false'::jsonb
              AND s.updated_at <= (SELECT min(updated_at) FROM share_settings)
            """, cancellationToken);
        if (changed == 0)
        {
            changed = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO share_settings (key, value, updated_at, updated_by)
                SELECT {key}, 'true'::jsonb, {now}, {memberId}
                WHERE EXISTS (SELECT 1 FROM setup_state WHERE id = 1 AND completed_at IS NOT NULL)
                ON CONFLICT (key) DO NOTHING
                """, cancellationToken);
        }
        return changed > 0;
    }

    /// <summary>The usage of stored files, for the dashboard.</summary>
    public async Task<ImageStorageUsage> UsageAsync(CancellationToken cancellationToken)
    {
        var files = await db.Set<ImageFileEntity>().AsNoTracking().CountAsync(cancellationToken);
        var bytes = files == 0 ? 0 : await db.Set<ImageFileEntity>().AsNoTracking().SumAsync(f => (long)f.ByteSize + (f.ThumbnailSize ?? 0), cancellationToken);
        return new ImageStorageUsage(files, bytes);
    }

    private async Task RecordAsync(string fingerprint, Guid? memberId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO object_storage_state (id, fingerprint, verified_at, verified_by) VALUES (1, {fingerprint}, {now}, {memberId})
            ON CONFLICT (id) DO UPDATE SET fingerprint = EXCLUDED.fingerprint, verified_at = EXCLUDED.verified_at, verified_by = EXCLUDED.verified_by
            """, cancellationToken);
        verification.Remember(fingerprint);
    }

    private async Task<StorageVerificationResult> RunTestAsync(CancellationToken cancellationToken)
    {
        var storage = services.GetRequiredService<IObjectStorage>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout * 3);
        var token = timeout.Token;
        var key = $"{ImageKeys.VerificationPrefix}{Secrets.NewId(24)}.txt";
        var content = Encoding.UTF8.GetBytes($"Metashare storage verification {Secrets.NewId(16)}\n");
        var step = "put";
        var created = false;
        try
        {
            await storage.PutAsync(key, content, "text/plain", token);
            created = true;
            step = "head";
            if (await storage.HeadAsync(key, token) is not { } head || head.Size != content.Length)
            {
                return Failure(step, "object_missing", "The test object was not found after uploading it.");
            }
            step = "get";
            await using (var stored = await storage.GetAsync(key, token))
            {
                if (stored is null)
                {
                    return Failure(step, "object_missing", "The test object could not be read back.");
                }
                using var buffer = new MemoryStream();
                await stored.Content.CopyToAsync(buffer, token);
                if (!buffer.ToArray().AsSpan().SequenceEqual(content))
                {
                    return Failure(step, "content_mismatch", "The test object came back with different content.");
                }
            }
            step = "list";
            var listed = false;
            await foreach (var item in storage.ListAsync(ImageKeys.VerificationPrefix, token))
            {
                listed |= item.Key == key;
            }
            if (!listed)
            {
                return Failure(step, "object_not_listed", "The test object did not appear when listing the bucket.");
            }
            step = "anonymous_read";
            var anonymous = await storage.AnonymousReadStatusAsync(key, token);
            if (anonymous is >= 200 and < 400)
            {
                return Failure(step, "bucket_public",
                    "The bucket allows reading without credentials. Make it private: Metashare delivers every image itself after checking access.");
            }
            step = "delete";
            await storage.DeleteAsync(key, token);
            created = false;
            if (await storage.HeadAsync(key, token) is not null)
            {
                return Failure(step, "object_not_deleted", "The test object still exists after deleting it.");
            }
            return new StorageVerificationResult(true);
        }
        catch (ObjectStorageException ex)
        {
            return Failure(step, ex.Code, ex.Code is "unreachable" or "timeout"
                ? "The storage service could not be reached. Check the endpoint and the network."
                : "The storage service refused the operation. Check the bucket, region, and credentials.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            health.Failed("timeout");
            return Failure(step, "timeout", "The storage service did not answer in time.");
        }
        finally
        {
            if (created)
            {
                try
                {
                    await storage.DeleteAsync(key, CancellationToken.None);
                }
                catch (ObjectStorageException)
                {
                    // A leftover probe object holds no image and is harmless.
                }
            }
        }
    }

    /// <summary>Reads a key that never exists; any answer from the provider counts as reachable.</summary>
    private async Task ProbeAsync(CancellationToken cancellationToken)
    {
        var storage = services.GetRequiredService<IObjectStorage>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            await storage.HeadAsync($"{ImageKeys.VerificationPrefix}probe", timeout.Token);
        }
        catch (ObjectStorageException)
        {
            // Recorded in the health state.
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            health.Failed("timeout");
        }
    }

    private static StorageVerificationResult Failure(string step, string error, string message) => new(false, step, error, message);

    private static void Authorize(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
    }

    public static MetashareException NotConfigured() =>
        new(ErrorKind.Conflict, "object_storage_not_configured",
            "Object storage is not configured. The operator sets the endpoint, region, bucket, and credentials in the deployment configuration.");
}
