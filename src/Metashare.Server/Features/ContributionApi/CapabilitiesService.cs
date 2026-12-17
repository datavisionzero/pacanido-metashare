using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.ApiAllowance;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Profiles;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContributionApi;

/// <summary>
/// The discovery document of the Contribution API: the contract version, the member and the key's effective rights per
/// action, restrictions that leave read access, the active profile with every offered field, the review policy, the
/// upload rules, the member's remaining capacity, the fixed limits, and today's request allowance. A snapshot: every
/// later request is decided with the state current then.
/// </summary>
public sealed class CapabilitiesService(
    MetashareDbContext db,
    TimeProvider clock,
    ShareSettingsStore settings,
    ProfileStore profiles,
    ReviewPolicyService policy,
    CatalogQueries queries,
    UnpublishedImageUsage images,
    MemberWriteGate writeGate,
    ObjectStorageConfiguration storage,
    DailyApiAllowance allowance)
{
    public const string ContractVersion = "1.0.0-draft.2";

    private static readonly (string Action, ApiKeyScope Scopes, Role MinimumRole, bool Writes)[] Actions =
    [
        ("read_records", 0, Role.Reader, false),
        ("preview_proposal", ApiKeyScope.Contribute, Role.Contributor, true),
        ("submit_proposal", ApiKeyScope.Contribute, Role.Contributor, true),
        ("manage_drafts", ApiKeyScope.ManageSubmissions, Role.Contributor, true),
        ("follow_submissions", ApiKeyScope.ManageSubmissions, Role.Contributor, false),
        ("reply_to_feedback", ApiKeyScope.ManageSubmissions, Role.Contributor, true),
        ("revise_submission", ApiKeyScope.Contribute | ApiKeyScope.ManageSubmissions, Role.Contributor, true),
        ("withdraw_submission", ApiKeyScope.ManageSubmissions, Role.Contributor, true),
        ("upload_images", ApiKeyScope.Contribute, Role.Contributor, true),
        ("add_versions", ApiKeyScope.Contribute, Role.Contributor, true),
        ("confirm_matches", ApiKeyScope.Confirm, Role.Reader, true),
        ("observe_matches", ApiKeyScope.Confirm, Role.Reader, true),
        ("report_matches", ApiKeyScope.Confirm, Role.Reader, true),
        ("request_archival", ApiKeyScope.Contribute, Role.Contributor, true),
        ("request_reactivation", ApiKeyScope.Contribute, Role.Contributor, true),
        ("request_reassignment", ApiKeyScope.Contribute, Role.Contributor, true),
    ];

    public async Task<JsonObject> GetAsync(Actor actor, MemberEntity member, CancellationToken cancellationToken)
    {
        var identity = (await db.QueryAsync("""
            SELECT s.share_id, m.contribution_id FROM setup_state s CROSS JOIN members m
            WHERE s.id = 1 AND m.id = @member
            """, r => (Share: r.GetGuid(0), Member: r.GetGuid(1)), cancellationToken, RawSql.Param("member", actor.MemberId))).Single();
        var now = clock.GetUtcNow();
        var snapshot = await settings.GetAsync(cancellationToken);
        var rules = await profiles.GetRulesAsync(cancellationToken);
        var effective = actor.EffectiveScopes & ApiPermissions.Every;
        var keyScopes = await db.Set<ApiKeys.ApiKeyEntity>().AsNoTracking()
            .Where(k => k.Id == actor.ApiKeyId).Select(k => k.Scopes).SingleOrDefaultAsync(cancellationToken);

        // A restriction that leaves read access blocks every action that writes.
        var restrictions = new JsonArray();
        string? writeBlock = null;
        if (await writeGate.EvaluateAsync(member, now, cancellationToken) is { } denial && ApiRestrictions.IsKnown(denial.Code))
        {
            writeBlock = denial.Code;
            restrictions.Add(JsonFrom(ApiRestrictions.Restriction(denial.Code, ApiRestrictions.ReadOnly, denial.Message)));
        }
        var artwork = snapshot.Get(ShareSettings.ArtworkEnabled);
        var actions = new JsonArray([.. Actions.Select(a =>
        {
            var missing = a.Scopes & ~effective;
            var blockedBy = a.Writes && writeBlock is not null ? writeBlock
                : a.Action == "upload_images" && !artwork ? "artwork_disabled"
                : null;
            var allowed = missing == 0 && (a.Scopes != 0 || effective != 0) && blockedBy is null;
            return (JsonNode)new JsonObject
            {
                ["action"] = a.Action,
                ["allowed"] = allowed,
                ["requiredPermissions"] = Strings(ApiPermissions.Names(a.Scopes)),
                ["missingPermissions"] = Strings(ApiPermissions.Names(missing)),
                ["minimumRole"] = a.MinimumRole.ToWire(),
                ["blockedBy"] = blockedBy,
            };
        })]);

        var minimum = await queries.MinimumConfirmationsAsync(cancellationToken);
        var route = ReviewPolicy.Decide(ReviewPolicyService.NewProposalInput(actor.Role, snapshot, reusesWork: false));
        var openSubmissions = await db.Set<SubmissionEntity>().CountAsync(s => s.AuthorId == actor.MemberId && s.Status == SubmissionStatuses.Pending, cancellationToken);
        var draftCount = await db.Set<DraftEntity>().CountAsync(d => d.AuthorId == actor.MemberId && d.ExpiresAt > now, cancellationToken);
        var imageUsage = await images.UsageAsync(actor.MemberId, cancellationToken);
        var maxOpen = snapshot.Get(ShareSettings.MaxOpenSubmissions);
        // Use the same count as the response headers without opening another connection inside the snapshot.
        var daily = allowance.CountedRequest ?? throw new InvalidOperationException("Discovery requires a counted API request.");
        var profile = rules.Profile;

        return new JsonObject
        {
            ["apiVersion"] = "1",
            ["contractVersion"] = ContractVersion,
            ["shareId"] = identity.Share,
            ["memberId"] = identity.Member,
            ["recordReadProof"] = effective.HasFlag(ApiKeyScope.Read),
            ["studioLogoArtwork"] = effective.HasFlag(ApiKeyScope.Read) && artwork && storage.IsConfigured,
            ["name"] = snapshot.Get(ShareSettings.ShareName) ?? "Metashare",
            ["authentication"] = "bearer",
            ["member"] = new JsonObject { ["username"] = actor.Username, ["role"] = actor.Role.ToWire() },
            ["rights"] = new JsonObject
            {
                ["keyPermissions"] = Strings(ApiPermissions.Names(keyScopes & ApiPermissions.Every)),
                ["effectivePermissions"] = Strings(ApiPermissions.Names(effective)),
                ["actions"] = actions,
            },
            ["restrictions"] = restrictions,
            ["profile"] = new JsonObject
            {
                ["id"] = profile.Id,
                ["revision"] = profile.PublisherRevision,
                ["name"] = profile.Name,
                ["standard"] = profile.IsStandard,
                ["exportAvailable"] = effective.HasFlag(ApiKeyScope.Read) && daily.Remaining > 0,
            },
            ["proposalActions"] = Strings(["create", "edit", "reactivate", "archive", "reassign"]),
            ["recordTypes"] = new JsonArray([.. RecordTypes.All.Select(type => (JsonNode)RecordTypeOf(type, rules))]),
            ["hashAlgorithms"] = Strings([OsHash.Algorithm]),
            ["review"] = new JsonObject
            {
                ["directPublication"] = route.Kind == ReviewRouteKind.PublishDirectly,
                ["automaticApproval"] = new JsonObject
                {
                    ["enabled"] = snapshot.Get(ShareSettings.AutomaticApprovalEnabled),
                    ["hours"] = snapshot.Get(ShareSettings.AutomaticApprovalEnabled) ? snapshot.Get(ShareSettings.AutomaticApprovalHours) : null,
                    ["withPotentialDuplicates"] = snapshot.Get(ShareSettings.AutomaticApprovalWithDuplicates),
                },
                ["alwaysManual"] = Strings(["archival", "reactivation", "reassignment", "loss_of_last_valid_version"]),
                ["correctionReminderHours"] = snapshot.Get(ShareSettings.CorrectionReminderHours),
                ["correctionCloseHours"] = snapshot.Get(ShareSettings.CorrectionCloseHours),
                ["eligibleReviewerAvailable"] = (await policy.EligibleReviewersAsync(actor.MemberId, cancellationToken)).Count > 0,
                ["minimumConfirmations"] = minimum,
                ["yourMatchesStartExact"] = MatchConfidenceRules.For(actor.Role, 0, minimum) == MatchConfidence.Exact,
            },
            ["uploads"] = new JsonObject
            {
                ["artworkEnabled"] = artwork,
                ["maxImageBytes"] = ImageRules.MaxUploadBytes,
                ["acceptedMediaTypes"] = Strings(["image/jpeg", "image/png", "image/webp", "image/gif"]),
                ["outputMediaType"] = "image/webp",
                ["maxImagesPerVideo"] = CatalogLimits.MaxImagesPerVideo,
                ["purposes"] = new JsonArray([.. new[] { ImagePurposes.Video, ImagePurposes.Portrait, ImagePurposes.Logo }.Select(p =>
                {
                    var bounds = ImageRules.BoundsFor(p);
                    return (JsonNode)new JsonObject { ["purpose"] = p, ["maxWidth"] = bounds.Width, ["maxHeight"] = bounds.Height };
                })]),
                ["thumbnailMaxSize"] = ImageRules.Thumbnail.Width,
                ["uploadHoldHours"] = (int)Images.ImageStore.UploadHoldDuration.TotalHours,
            },
            ["capacity"] = new JsonObject
            {
                ["openSubmissions"] = Usage(maxOpen, openSubmissions),
                ["drafts"] = Usage(WorkLimits.MaxDrafts, draftCount),
                ["unpublishedImageBytes"] = Usage(WorkLimits.UnpublishedImageBudgetBytes, imageUsage),
                ["recordsPerSubmission"] = CatalogLimits.MaxProposalItems,
            },
            ["limits"] = new JsonObject
            {
                ["maxRequestBytes"] = ApiJson.MaxRequestBytes,
                ["maxProposalItems"] = CatalogLimits.MaxProposalItems,
                ["maxPageSize"] = SubmissionFeed.MaxLimit,
                ["operationIdWindowHours"] = (int)OperationReceipts.Window.TotalHours,
                ["checkpointLifetimeHours"] = (int)SubmissionFeed.CheckpointLifetime.TotalHours,
                ["draftRetentionDays"] = CatalogLimits.DraftRetentionDays,
            },
            ["dailyRequests"] = new JsonObject
            {
                ["limit"] = daily.Limit,
                ["remaining"] = daily.Remaining,
                ["resetAt"] = daily.ResetsAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            },
        };
    }

    private static JsonObject RecordTypeOf(RecordType type, CatalogRules rules)
    {
        var definition = rules.Profile.Definition;
        var required = rules.Requirements.For(type);
        var fields = new JsonArray();
        foreach (var field in RecordFields.For(type).Where(f => definition.IsEnabled(type, f)))
        {
            if (field.IsImage && !rules.ArtworkEnabled)
            {
                continue;
            }
            var codes = definition.CodeTable(type, field.Name);
            var byShare = required.Contains(field.Name);
            var node = new JsonObject
            {
                ["name"] = field.Name,
                ["kind"] = KindOf(field, codes is not null),
                ["required"] = field.Required || byShare,
            };
            if (definition.Label(type, field.Name) is { } label)
            {
                node["label"] = label;
            }
            if (field.Required || byShare)
            {
                node["requiredBy"] = field.Required ? "catalog" : "share";
            }
            if (field.MaxLength > 0 && field.Kind is FieldKind.Name or FieldKind.Text or FieldKind.Url or FieldKind.NameList or FieldKind.ExternalId)
            {
                node["maxLength"] = field.MaxLength;
            }
            if (field.MaxItems > 0)
            {
                node["maxItems"] = field.MaxItems;
            }
            if (field.Target is { } target)
            {
                node["target"] = target.ToWire();
            }
            if (field.Kind == FieldKind.ExternalId && definition.ExternalSystem(type, field.Name) is { } system)
            {
                node["system"] = system;
            }
            if (codes is not null)
            {
                node["codes"] = new JsonArray([.. codes.Values.OrderBy(c => c.Value).Select(c => (JsonNode)new JsonObject
                {
                    ["id"] = c.Value,
                    ["meaning"] = c.Meaning,
                    ["deprecated"] = c.Deprecated,
                })]);
            }
            if (field.ImagePurpose is { } purpose)
            {
                node["imagePurpose"] = purpose;
            }
            fields.Add(node);
        }
        return new JsonObject { ["type"] = type.ToWire(), ["primaryField"] = type.PrimaryField(), ["fields"] = fields };
    }

    private static string KindOf(FieldSpec field, bool coded) => field.Kind switch
    {
        _ when coded => "code",
        FieldKind.Name => "name",
        FieldKind.NameList => "nameList",
        FieldKind.Text => "text",
        FieldKind.Date => "date",
        FieldKind.Url => "url",
        FieldKind.Reference => "reference",
        FieldKind.ReferenceList => "referenceList",
        FieldKind.Credits => "credits",
        FieldKind.Integer => "integer",
        FieldKind.Boolean => "boolean",
        FieldKind.Code => "code",
        FieldKind.ExternalId => "externalId",
        FieldKind.Image => "image",
        FieldKind.ImageList => "imageList",
        FieldKind.ImageSelection => "imageSelection",
        _ => "text",
    };

    private static JsonObject Usage(long maximum, long usage) => new()
    {
        ["maximum"] = maximum,
        ["usage"] = usage,
        ["remaining"] = Math.Max(0, maximum - usage),
    };

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)JsonValue.Create(v))]);

    private static JsonObject JsonFrom(IReadOnlyDictionary<string, object?> values)
    {
        var node = new JsonObject();
        foreach (var (key, value) in values)
        {
            node[key] = value is null ? null : JsonValue.Create(value.ToString());
        }
        return node;
    }
}
