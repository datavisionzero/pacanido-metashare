using System.Text;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Email;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Notifications;

/// <summary>The email delivery states of a notice (column <c>notifications.email_state</c>).</summary>
public static class EmailStates
{
    public const string Pending = "pending";
    public const string Digest = "digest";
    public const string Sending = "sending";
    public const string DigestSending = "digest_sending";
    public const string Sent = "sent";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
    public const string Unknown = "unknown";
}

/// <summary>What one dispatcher run did, for tests and logs.</summary>
public sealed record DispatchResult(int Sent, int Skipped, int Queued, int Digests, int EmptyDigests, int Failed);

/// <summary>
/// Emails notices (decision record 0028). In-app notices are stored by the event; this dispatcher only decides about
/// email, so a member gets every notice in the app whatever happens here.
/// <list type="bullet">
/// <item>Each pending notice is claimed in a committed transaction (<c>FOR UPDATE SKIP LOCKED</c> and a state change)
/// before anything is sent, so a competing worker or a retry never sends it twice. A claim left by a crash becomes
/// <c>unknown</c> after <see cref="StaleClaim"/> and is never sent again.</item>
/// <item>At send time it rechecks SMTP, the verified address, the member's current delivery choice, account state,
/// permissions, the subject, and deadlines (<see cref="NotificationRelevance"/>).</item>
/// <item>Digest notices wait for the next digest at <see cref="DigestTimeOfDay"/> UTC. One row per member and day in
/// <c>notification_digests</c> is the claim, so each member gets at most one digest per day. After downtime, every
/// waiting notice goes into one digest; an empty digest is skipped.</item>
/// </list>
/// </summary>
public sealed class NotificationEmailDispatcher(IServiceScopeFactory scopes, TimeProvider clock, ILogger<NotificationEmailDispatcher> logger)
{
    public static readonly TimeSpan DigestTimeOfDay = TimeSpan.FromHours(7);
    public static readonly TimeSpan StaleClaim = TimeSpan.FromMinutes(15);
    public const int MaxAttempts = 3;
    public const int BatchSize = 50;

    /// <summary>The start of the digest window that ended most recently: today's digest time, or yesterday's before it.</summary>
    public static DateTimeOffset DigestCutoff(DateTimeOffset now)
    {
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero) + DigestTimeOfDay;
        return now >= today ? today : today.AddDays(-1);
    }

    public async Task<DispatchResult> RunAsync(CancellationToken cancellationToken = default)
    {
        await RecoverStaleClaimsAsync(cancellationToken);
        var (sent, skipped, queued, failed) = await RunImmediateAsync(cancellationToken);
        var (digests, empty, digestFailed) = await RunDigestsAsync(cancellationToken);
        return new DispatchResult(sent, skipped, queued, digests, empty, failed + digestFailed);
    }

    private async Task RecoverStaleClaimsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MetashareDbContext>();
        var before = clock.GetUtcNow() - StaleClaim;
        // Whether the email left before the crash is unknown; sending again could deliver it twice.
        await db.Database.ExecuteSqlAsync($"""
            UPDATE notifications SET email_state = 'unknown'
            WHERE email_state IN ('sending', 'digest_sending') AND email_claimed_at < {before}
            """, cancellationToken);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE notification_digests SET state = 'unknown', finished_at = {clock.GetUtcNow()}
            WHERE state = 'sending' AND claimed_at < {before}
            """, cancellationToken);
    }

    private async Task<(int Sent, int Skipped, int Queued, int Failed)> RunImmediateAsync(CancellationToken cancellationToken)
    {
        int sent = 0, skipped = 0, queued = 0, failed = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MetashareDbContext>();
            var now = clock.GetUtcNow();
            var claimed = await db.QueryAsync("""
                UPDATE notifications SET email_state = 'sending', email_claimed_at = @now, email_attempts = email_attempts + 1
                WHERE id IN (
                    SELECT id FROM notifications
                    WHERE email_state = 'pending' AND (email_retry_at IS NULL OR email_retry_at <= @now)
                    ORDER BY created_at, id
                    LIMIT @limit
                    FOR UPDATE SKIP LOCKED)
                  AND email_state = 'pending'
                RETURNING id
                """, r => r.GetGuid(0), cancellationToken, RawSql.Param("now", now), RawSql.Param("limit", BatchSize));
            if (claimed.Count == 0)
            {
                break;
            }
            var context = await DeliveryContext.LoadAsync(scope.ServiceProvider, cancellationToken);
            var notices = await db.Set<NotificationEntity>().Where(n => claimed.Contains(n.Id)).OrderBy(n => n.CreatedAt).ThenBy(n => n.Id).ToListAsync(cancellationToken);
            foreach (var notice in notices)
            {
                var outcome = await DeliverAsync(scope.ServiceProvider, context, notice, cancellationToken);
                switch (outcome)
                {
                    case EmailStates.Sent: sent++; break;
                    case EmailStates.Digest: queued++; break;
                    case EmailStates.Failed: failed++; break;
                    case EmailStates.Pending: break;
                    default: skipped++; break;
                }
            }
        }
        return (sent, skipped, queued, failed);
    }

    /// <summary>Decides one claimed notice and records the outcome only if the claim is still this worker's.</summary>
    private async Task<string> DeliverAsync(IServiceProvider services, DeliveryContext context, NotificationEntity notice, CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<MetashareDbContext>();
        var claimedAt = notice.EmailClaimedAt;
        var (state, reason) = await DecideAsync(services, context, notice, cancellationToken);
        if (state == EmailStates.Sending)
        {
            var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == notice.MemberId, cancellationToken);
            var relevance = await services.GetRequiredService<NotificationRelevance>().CheckAsync(notice, member, cancellationToken);
            var message = new EmailMessage(member.Email!, $"[{context.ShareName}] {NotificationEmailText.Title(notice.Kind)}",
                SingleBody(context, notice, relevance));
            try
            {
                await services.GetRequiredService<EmailDelivery>().SendAsync(context.Server!, message, cancellationToken);
                (state, reason) = (EmailStates.Sent, null);
            }
            catch (EmailDeliveryException)
            {
                // The server refused or could not be reached; retry later unless the attempts are used up.
                (state, reason) = notice.EmailAttempts >= MaxAttempts ? (EmailStates.Failed, "delivery_failed") : (EmailStates.Pending, null);
            }
        }
        var now = clock.GetUtcNow();
        var retryAt = state == EmailStates.Pending ? now + TimeSpan.FromMinutes(5 * notice.EmailAttempts) : (DateTimeOffset?)null;
        var emailedAt = state == EmailStates.Sent ? now : (DateTimeOffset?)null;
        await db.Database.ExecuteSqlAsync($"""
            UPDATE notifications
            SET email_state = {state}, email_skip_reason = {reason}, email_retry_at = {retryAt}, emailed_at = {emailedAt}
            WHERE id = {notice.Id} AND email_state = 'sending' AND email_claimed_at = {claimedAt}
            """, cancellationToken);
        return state;
    }

    /// <summary>Returns <c>sending</c> when the notice should be emailed now, or the final state with its reason.</summary>
    private static async Task<(string State, string? Reason)> DecideAsync(IServiceProvider services, DeliveryContext context, NotificationEntity notice, CancellationToken cancellationToken)
    {
        if (context.Server is null)
        {
            return (EmailStates.Skipped, "email_off");
        }
        var db = services.GetRequiredService<MetashareDbContext>();
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleOrDefaultAsync(m => m.Id == notice.MemberId, cancellationToken);
        if (member is null || member.Email is null || member.EmailVerifiedAt is null)
        {
            return (EmailStates.Skipped, "no_verified_email");
        }
        var stored = await services.GetRequiredService<NotificationPreferenceService>().LoadAsync(member.Id, cancellationToken);
        var delivery = NotificationPreferenceService.DeliveryOf(notice.Kind, stored);
        if (delivery == NotificationDelivery.InApp)
        {
            return (EmailStates.Skipped, "in_app_only");
        }
        var relevance = await services.GetRequiredService<NotificationRelevance>().CheckAsync(notice, member, cancellationToken);
        if (!relevance.Relevant)
        {
            return (EmailStates.Skipped, relevance.Reason);
        }
        return delivery == NotificationDelivery.Digest ? (EmailStates.Digest, null) : (EmailStates.Sending, null);
    }

    private async Task<(int Digests, int Empty, int Failed)> RunDigestsAsync(CancellationToken cancellationToken)
    {
        int digests = 0, empty = 0, failed = 0;
        var cutoff = DigestCutoff(clock.GetUtcNow());
        var day = DateOnly.FromDateTime(cutoff.UtcDateTime);
        List<Guid> members;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MetashareDbContext>();
            members = await db.QueryAsync("""
                SELECT DISTINCT n.member_id FROM notifications n
                WHERE n.email_state = 'digest' AND n.created_at < @cutoff
                  AND NOT EXISTS (SELECT 1 FROM notification_digests d WHERE d.member_id = n.member_id AND d.digest_day = @day)
                """, r => r.GetGuid(0), cancellationToken, RawSql.Param("cutoff", cutoff), RawSql.Param("day", day));
        }
        foreach (var memberId in members)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            await using var scope = scopes.CreateAsyncScope();
            var outcome = await SendDigestAsync(scope.ServiceProvider, memberId, day, cutoff, cancellationToken);
            switch (outcome)
            {
                case "sent": digests++; break;
                case "empty": empty++; break;
                case "failed": failed++; break;
            }
        }
        return (digests, empty, failed);
    }

    private async Task<string?> SendDigestAsync(IServiceProvider services, Guid memberId, DateOnly day, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<MetashareDbContext>();
        var now = clock.GetUtcNow();
        // The claim: one digest per member and day, whichever worker inserts the row first.
        var won = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO notification_digests (member_id, digest_day, state, claimed_at) VALUES ({memberId}, {day}, 'sending', {now})
            ON CONFLICT (member_id, digest_day) DO NOTHING
            """, cancellationToken);
        if (won == 0)
        {
            return null;
        }
        var claimed = await db.QueryAsync("""
            UPDATE notifications SET email_state = 'digest_sending', email_claimed_at = @now
            WHERE id IN (
                SELECT id FROM notifications
                WHERE member_id = @member AND email_state = 'digest' AND created_at < @cutoff
                FOR UPDATE SKIP LOCKED)
              AND email_state = 'digest'
            RETURNING id
            """, r => r.GetGuid(0), cancellationToken, RawSql.Param("now", now), RawSql.Param("member", memberId), RawSql.Param("cutoff", cutoff));
        var notices = await db.Set<NotificationEntity>().AsNoTracking().Where(n => claimed.Contains(n.Id))
            .OrderBy(n => n.CreatedAt).ThenBy(n => n.Id).ToListAsync(cancellationToken);
        var context = await DeliveryContext.LoadAsync(services, cancellationToken);
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleOrDefaultAsync(m => m.Id == memberId, cancellationToken);
        var relevance = services.GetRequiredService<NotificationRelevance>();
        var stored = member is null ? [] : await services.GetRequiredService<NotificationPreferenceService>().LoadAsync(memberId, cancellationToken);
        var included = new List<(NotificationEntity Notice, NoticeRelevance Relevance)>();
        var skipped = new List<(Guid Id, string Reason)>();
        foreach (var notice in notices)
        {
            if (context.Server is null)
            {
                skipped.Add((notice.Id, "email_off"));
                continue;
            }
            if (member?.Email is null || member.EmailVerifiedAt is null)
            {
                skipped.Add((notice.Id, "no_verified_email"));
                continue;
            }
            if (NotificationPreferenceService.DeliveryOf(notice.Kind, stored) == NotificationDelivery.InApp)
            {
                skipped.Add((notice.Id, "in_app_only"));
                continue;
            }
            var check = await relevance.CheckAsync(notice, member, cancellationToken);
            if (check.Relevant)
            {
                included.Add((notice, check));
            }
            else
            {
                skipped.Add((notice.Id, check.Reason ?? "no_longer_relevant"));
            }
        }
        foreach (var (id, reason) in skipped)
        {
            await db.Database.ExecuteSqlAsync($"UPDATE notifications SET email_state = 'skipped', email_skip_reason = {reason} WHERE id = {id} AND email_state = 'digest_sending'", cancellationToken);
        }
        string state;
        if (included.Count == 0)
        {
            state = "empty";
        }
        else
        {
            var body = DigestBody(context, included);
            var subject = included.Count == 1
                ? $"[{context.ShareName}] Daily summary: 1 update"
                : $"[{context.ShareName}] Daily summary: {included.Count} updates";
            try
            {
                await services.GetRequiredService<EmailDelivery>().SendAsync(context.Server!, new EmailMessage(member!.Email!, subject, body), cancellationToken);
                state = "sent";
            }
            catch (EmailDeliveryException)
            {
                // A digest is not retried: the notices stay in the app, and the next digest starts after this one.
                state = "failed";
            }
            var ids = included.Select(i => i.Notice.Id).ToArray();
            var noticeState = state == "sent" ? EmailStates.Sent : EmailStates.Failed;
            var emailedAt = state == "sent" ? clock.GetUtcNow() : (DateTimeOffset?)null;
            await db.Database.ExecuteSqlAsync($"""
                UPDATE notifications SET email_state = {noticeState}, emailed_at = {emailedAt}, email_skip_reason = NULL
                WHERE id = ANY({ids}) AND email_state = 'digest_sending'
                """, cancellationToken);
        }
        await db.Database.ExecuteSqlAsync($"""
            UPDATE notification_digests SET state = {state}, item_count = {included.Count}, finished_at = {clock.GetUtcNow()}
            WHERE member_id = {memberId} AND digest_day = {day}
            """, cancellationToken);
        if (state == "failed")
        {
            logger.LogWarning("A daily digest could not be delivered");
        }
        return state;
    }

    private static string SingleBody(DeliveryContext context, NotificationEntity notice, NoticeRelevance relevance)
    {
        var text = new StringBuilder();
        text.AppendLine(NotificationEmailText.Title(notice.Kind) + ".");
        if (NotificationEmailText.DeadlineLine(notice.Kind, relevance.Deadline) is { } deadline)
        {
            text.AppendLine(deadline);
        }
        text.AppendLine();
        text.AppendLine("Sign in to read the details:");
        text.AppendLine(context.LinkFor(notice));
        AppendFooter(text, context);
        return text.ToString();
    }

    private static string DigestBody(DeliveryContext context, IReadOnlyList<(NotificationEntity Notice, NoticeRelevance Relevance)> items)
    {
        var text = new StringBuilder();
        text.AppendLine($"Your daily summary from {context.ShareName}. Sign in to read the details.");
        foreach (var (notice, relevance) in items)
        {
            text.AppendLine();
            text.AppendLine($"- {NotificationEmailText.Title(notice.Kind)} ({NotificationEmailText.Format(notice.CreatedAt)})");
            if (NotificationEmailText.DeadlineLine(notice.Kind, relevance.Deadline) is { } deadline)
            {
                text.AppendLine($"  {deadline}");
            }
            text.AppendLine($"  {context.LinkFor(notice)}");
        }
        AppendFooter(text, context);
        return text.ToString();
    }

    private static void AppendFooter(StringBuilder text, DeliveryContext context)
    {
        text.AppendLine();
        text.AppendLine("You get this email because of your notification settings. Change them here:");
        text.AppendLine(new Uri(context.PublicUrl, "account/notifications").ToString());
    }

    /// <summary>The settings one batch delivers with: the SMTP server, or null while delivery is off.</summary>
    private sealed record DeliveryContext(SmtpServer? Server, string ShareName, Uri PublicUrl)
    {
        public static async Task<DeliveryContext> LoadAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            var snapshot = await services.GetRequiredService<ShareSettingsStore>().GetAsync(cancellationToken);
            var server = NotificationPreferenceService.EmailAvailable(snapshot)
                ? services.GetRequiredService<EmailDelivery>().ServerFrom(snapshot)
                : null;
            return new DeliveryContext(server, snapshot.Get(ShareSettings.ShareName) ?? "Metashare", services.GetRequiredService<MetashareOptions>().PublicUrl);
        }

        public string LinkFor(NotificationEntity notice) =>
            new Uri(PublicUrl, (NotificationSubjects.Link(notice.SubjectType, notice.SubjectId) ?? "/notifications").TrimStart('/')).ToString();
    }
}

/// <summary>Runs the dispatcher on the worker's poll interval. Disabled with the scheduled action worker in extended tests.</summary>
public sealed class NotificationEmailWorker(NotificationEmailDispatcher dispatcher, MetashareOptions options, TimeProvider clock, ILogger<NotificationEmailWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.WorkerEnabled)
        {
            return;
        }
        var interval = options.WorkerPollInterval < TimeSpan.FromSeconds(30) ? options.WorkerPollInterval : TimeSpan.FromSeconds(30);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await dispatcher.RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError("The notification email worker failed with {ExceptionType}; it will retry", ex.GetType().Name);
            }
            try
            {
                await Task.Delay(interval, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
