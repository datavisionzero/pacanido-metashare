using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.ContentReports;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Community;

/// <summary>The separate contribution counts of a profile. Never a list of hashes or rejected work.</summary>
public sealed record ProfileCounts(int PublishedContributions, int OsHashesSubmitted, int MatchesConfirmed);

/// <summary>
/// A member's community profile as other signed-in members see it. The display name, bio, and picture leave out
/// anything an Administrator hid after a report (decision record 0021). Never an email address, library details, API
/// usage, rejected submissions, or individual hashes.
/// </summary>
public sealed record MemberProfileView(
    string Username,
    string? DisplayName,
    string Role,
    DateTimeOffset JoinedAt,
    string? PictureImageId,
    string? Bio,
    ProfileCounts Counts,
    bool IsSelf);

/// <summary>The signed-in member's own profile fields for the account page.</summary>
public sealed record OwnProfileView(string? DisplayName, string? Bio, bool CommunityProfiles, bool BioRestricted);

public sealed record UpdateBioRequest(string? Bio);

/// <summary>Community profiles (vision "Community profiles"): profile pages, the bio, and the share-wide switch.</summary>
public sealed class MemberProfileService(MetashareDbContext db, ShareSettingsStore settings, MemberReferences members)
{
    public const int BioMaxLength = 500;

    public async Task<MemberProfileView> GetAsync(Actor actor, string username, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.BrowseCatalog);
        if (!(await settings.GetAsync(cancellationToken)).Get(ShareSettings.CommunityProfilesEnabled))
        {
            throw MetashareException.NotFound("profiles_disabled", "Community profiles are turned off on this share.");
        }
        var normalized = AccountRules.NormalizeUsername(username ?? "");
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleOrDefaultAsync(m => m.UsernameNormalized == normalized, cancellationToken);
        if (member is null || member.Status != MemberStatus.Active)
        {
            // Deleted accounts and accounts awaiting deletion have no profile page.
            throw MetashareException.NotFound("member_not_found", "This member does not exist.");
        }
        var reference = (await members.LoadAsync([member.Id], cancellationToken)).Of(member.Id);
        var isSelf = member.Id == actor.MemberId;
        var displayName = await ProfileRestrictions.VisibleDisplayNameAsync(db, member.Id, member.DisplayName, cancellationToken);
        var bio = await ProfileRestrictions.HidesValueAsync(db, member.Id, member.Bio, cancellationToken) ? null : member.Bio;
        return new MemberProfileView(member.Username, displayName, member.Role.ToWire(), member.CreatedAt, reference.PictureImageId, bio,
            await CountsAsync(member.Id, cancellationToken), isSelf);
    }

    public async Task<ProfileCounts> CountsAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync("""
            SELECT
                (SELECT count(*) FROM record_revisions WHERE author_id = @id)::int,
                (SELECT count(DISTINCT hash) FROM hash_associations WHERE supplied_by = @id AND state = 'live')::int,
                (SELECT count(*) FROM hash_confirmations WHERE member_id = @id AND removed_at IS NULL)::int
            """, r => new ProfileCounts(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2)), cancellationToken, RawSql.Param("id", memberId));
        return rows[0];
    }

    public async Task<OwnProfileView> GetOwnAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        return new OwnProfileView(member.DisplayName, member.Bio,
            (await settings.GetAsync(cancellationToken)).Get(ShareSettings.CommunityProfilesEnabled),
            await ProfileRestrictions.HidesValueAsync(db, member.Id, member.Bio, cancellationToken));
    }

    public async Task<OwnProfileView> UpdateBioAsync(Actor actor, UpdateBioRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var bio = request.Bio?.Trim();
        if (string.IsNullOrEmpty(bio))
        {
            bio = null;
        }
        var errors = new FieldErrors();
        if (bio is not null && AccountRules.CountCharacters(bio) > BioMaxLength)
        {
            errors.Add("bio", "length", $"Use at most {BioMaxLength:D} characters for the bio.");
        }
        if (await ProfileRestrictions.HidesValueAsync(db, actor.MemberId, bio, cancellationToken))
        {
            // A profile restriction cannot be lifted by entering the hidden text again (decision record 0021).
            errors.Add("bio", "content_restricted", "An Administrator hid this bio after a report. Write a different one.");
        }
        errors.ThrowIfAny();
        await db.Set<MemberEntity>().Where(m => m.Id == actor.MemberId)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.Bio, bio), cancellationToken);
        return await GetOwnAsync(actor, cancellationToken);
    }
}
