using System.Text.Json.Nodes;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContributionApi;

/// <summary>
/// The outcome of a successful write, or of a refusal whose effect must stay (409 <c>hash_conflict</c> of a flagged
/// claim): its status, the receipt kept for retries (identifiers and outcomes only, never request content, images, or
/// hashes), and the response body of the first attempt.
/// </summary>
public sealed record ApiWrite(int Status, JsonObject Receipt, object? Body);

/// <summary>
/// Idempotent writes of the Contribution API (decision record 0022). A write runs in one transaction that first takes
/// a transaction-level advisory lock on the member and operation ID, so simultaneous retries serialize: the first
/// acts, the others wait and then replay its receipt. The receipt is inserted in the same transaction as the effect,
/// so a failed attempt leaves nothing and a retry acts again. A receipt is recognized for 24 hours; another operation
/// or payload under the same operation ID is refused with <c>idempotency_key_reused</c>. Receipts belong to the
/// member, not the key, so a retry after key rotation replays as well. Permissions and restrictions were checked for
/// this request before the receipt is read.
/// </summary>
public sealed class OperationReceipts(MetashareDbContext db, TimeProvider clock, RequestActor current)
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    public const string ReplayedHeader = "Idempotency-Replayed";

    public async Task<IResult> RunAsync(
        HttpContext http, string digest, Func<CancellationToken, Task<ApiWrite>> act, Func<int, JsonObject, CancellationToken, Task<object?>> replay)
    {
        var cancellationToken = http.RequestAborted;
        var actor = current.Require();
        var key = ApiRequestContext.Of(http).OperationKey ?? throw new InvalidOperationException("A write needs its operation ID.");
        var operation = Describe(http);
        var now = clock.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"{actor.MemberId:N}:{key}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 2210))", cancellationToken);
        var existing = (await db.QueryAsync("""
            SELECT operation, payload_digest, status, result::text FROM api_operation_receipts
            WHERE member_id = @member AND operation_key = @key AND created_at > @since
            """, r => (Operation: r.GetString(0), Digest: r.GetString(1), Status: r.GetInt32(2), Result: r.IsDBNull(3) ? null : r.GetString(3)),
            cancellationToken, RawSql.Param("member", actor.MemberId), RawSql.Param("key", key), RawSql.Param("since", now - Window))).SingleOrDefault();
        if (existing.Operation is not null)
        {
            if (existing.Operation != operation || existing.Digest != digest)
            {
                throw new MetashareException(ErrorKind.Conflict, "idempotency_key_reused",
                    "This operation ID was already used for a different request in the last 24 hours. Use a new operation ID for a new change.");
            }
            await transaction.RollbackAsync(cancellationToken);
            var receipt = existing.Result is null ? [] : JsonNode.Parse(existing.Result)?.AsObject() ?? [];
            var body = await replay(existing.Status, receipt, cancellationToken);
            http.Response.Headers[ReplayedHeader] = "true";
            return Respond(http, existing.Status, body);
        }

        var outcome = await act(cancellationToken);
        await db.ExecuteAsync("""
            INSERT INTO api_operation_receipts (member_id, operation_key, operation, payload_digest, status, result, created_at)
            VALUES (@member, @key, @operation, @digest, @status, @result::jsonb, @now)
            ON CONFLICT (member_id, operation_key) DO UPDATE
            SET operation = excluded.operation, payload_digest = excluded.payload_digest, status = excluded.status,
                result = excluded.result, created_at = excluded.created_at
            """, cancellationToken,
            RawSql.Param("member", actor.MemberId), RawSql.Param("key", key), RawSql.Param("operation", operation),
            RawSql.Param("digest", digest), RawSql.Param("status", outcome.Status), RawSql.Param("result", outcome.Receipt.ToJsonString()),
            RawSql.Param("now", now));
        await transaction.CommitAsync(cancellationToken);
        return Respond(http, outcome.Status, outcome.Body);
    }

    /// <summary>Deletes receipts older than the retry window.</summary>
    public static Task<int> PruneAsync(MetashareDbContext db, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.ExecuteAsync("DELETE FROM api_operation_receipts WHERE created_at <= @since", cancellationToken, RawSql.Param("since", now - Window));

    /// <summary>The operation a receipt belongs to: method, route template, and path values.</summary>
    public static string Describe(HttpContext http)
    {
        var pattern = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? http.Request.Path.Value ?? "";
        var values = http.Request.RouteValues.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}");
        return $"{http.Request.Method} {pattern} {string.Join("&", values)}".Trim();
    }

    private static IResult Respond(HttpContext http, int status, object? body) =>
        status == StatusCodes.Status204NoContent ? Results.NoContent()
        : ApiJson.Result(body is ErrorBody error ? ErrorResults.WithContributionDocumentation(http, error) : body, status);
}

/// <summary>
/// A row of <c>api_operation_receipts</c>. <see cref="OperationReceipts"/> reads and writes it with SQL under its advisory
/// lock; the mapping keeps the schema check and backups aware of the table.
/// </summary>
public sealed class ApiOperationReceiptEntity
{
    public Guid MemberId { get; set; }

    public string OperationKey { get; set; } = "";

    public string Operation { get; set; } = "";

    public string PayloadDigest { get; set; } = "";

    public int Status { get; set; }

    public string? Result { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class ApiOperationReceiptEntityConfiguration : IEntityTypeConfiguration<ApiOperationReceiptEntity>
{
    public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<ApiOperationReceiptEntity> builder)
    {
        builder.ToTable("api_operation_receipts");
        builder.HasKey(r => new { r.MemberId, r.OperationKey });
        builder.Property(r => r.Result).HasColumnType("jsonb");
    }
}
