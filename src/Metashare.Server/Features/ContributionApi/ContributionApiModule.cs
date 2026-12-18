using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Archive;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.HashModeration;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Profiles;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.ContributionApi;

public sealed record ObservationBody(MatchObservation[]? Items);

public sealed record ApiResolution(string? Ref, string? Field, string? Item, string? Choice, JsonNode? Value);

public sealed record ProposalBody(IReadOnlyList<JsonObject?>? Items, IReadOnlyList<ApiResolution?>? Resolutions, string? PreviewToken);

public sealed record PreviewBody(IReadOnlyList<JsonObject?>? Items, IReadOnlyList<ApiResolution?>? Resolutions);

public sealed record CreateDraftBody(IReadOnlyList<JsonObject?>? Items, Guid? ReplaceDraftId);

public sealed record UpdateDraftBody(int? Version, IReadOnlyList<JsonObject?>? Items, IReadOnlyList<string>? RemoveItems);

public sealed record SubmitDraftBody(int? Version, IReadOnlyList<ApiResolution?>? Resolutions, string? PreviewToken);

public sealed record DraftPreviewBody(int? Version, IReadOnlyList<ApiResolution?>? Resolutions);

public sealed record RevisionBody(
    int? Revision, IReadOnlyList<JsonObject?>? Items, IReadOnlyList<string>? RemoveItems, IReadOnlyList<ApiResolution?>? Resolutions, string? PreviewToken);

public sealed record RevisionPreviewBody(int? Revision, IReadOnlyList<JsonObject?>? Items, IReadOnlyList<string>? RemoveItems, IReadOnlyList<ApiResolution?>? Resolutions);

public sealed record WithdrawBody(int? Revision);

public sealed record CommentBody(string? Body, Guid? ParentId, CommentTarget? Target);

public sealed record AddVersionBody(string? Oshash, string? Label, long? FileSize, int? Width, int? Height, double? DurationSeconds);

public sealed record ConsentBody(bool? FileSize, bool? Resolution, bool? DurationSeconds);

public sealed record ConfirmBody(ConsentBody? Consent, long? FileSize, int? Width, int? Height, double? DurationSeconds);

public sealed record ReportBody(string? Explanation, string? SuggestedVideoId);

/// <summary>A page of the caller's own match reports. <c>next</c> is absent on the last page.</summary>
public sealed record ApiMatchReportPage(IReadOnlyList<OwnReportView> Items, string? Next);

/// <summary>
/// The paging cursor of the caller's own match reports: the change time and ID of the last report of the previous
/// page. It names nothing but a position in the caller's own list, so it needs no protection.
/// </summary>
public static class ReportCursor
{
    private const string Prefix = "mr1.";

    public static string Issue(OwnReportView last) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Prefix}{last.UpdatedAt.UtcTicks}.{last.Id:N}");

    public static (DateTimeOffset UpdatedAt, Guid Id) Read(string cursor)
    {
        var parts = cursor.Length <= 80 && cursor.StartsWith(Prefix, StringComparison.Ordinal) ? cursor[Prefix.Length..].Split('.') : [];
        if (parts.Length == 2
            && long.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks)
            && ticks <= DateTimeOffset.MaxValue.UtcTicks
            && Guid.TryParseExact(parts[1], "N", out var id))
        {
            return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }
        throw new MetashareException(ErrorKind.BadRequest, "invalid_cursor", "This cursor is not valid. List your reports again without a cursor.");
    }
}

/// <summary>
/// The Contribution API (<c>/api/contributions/v1</c>, decision record 0022). Every operation calls the shared
/// services of the web app, which check the member's current role and state, validate, and publish or queue exactly
/// as they do for the web. This module adds the key permissions per operation, operation IDs for safe retries, the
/// partial-update item shape, the status feed, and the contract's response shapes. No review, moderation, or
/// administration is reachable here.
/// </summary>
public sealed class ContributionApiModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ApiProposals>();
        services.AddScoped<ContributionRecords>();
        services.AddScoped<EditorRecords>();
        services.AddScoped<RecordResolver>();
        services.AddScoped<ContributionApiViews>();
        services.AddScoped<SubmissionFeed>();
        services.AddScoped<OperationReceipts>();
        services.AddScoped<CapabilitiesService>();
        services.AddScoped<IScheduledActionHandler, ContributionApiCleanupHandler>();
        services.AddScoped<IStartupTask, ContributionApiCleanupStartupTask>();
        services.AddScoped<Members.IMemberLifecycleHandler, ContributionApiLifecycleHandler>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        // A subgroup, so the operation filter applies only to the contract's operations.
        var api = routes.ContributionApi.MapGroup("").AddEndpointFilter<ContributionApiFilter>().AddEndpointFilter<StorageErrorFilter>();
        const ApiKeyScope Confirm = ApiKeyScope.Confirm;
        const ApiKeyScope Contribute = ApiKeyScope.Contribute;
        const ApiKeyScope Manage = ApiKeyScope.ManageSubmissions;
        var any = ApiPermissions.Every;

        // Read discovery and the published file from a consistent view of the share on each request.
        var reads = api.MapGroup("").AddEndpointFilter<ReadSnapshotFilter>();
        reads.MapGet("/capabilities", async (RequestActor current, CapabilitiesService service, CancellationToken ct) =>
            ApiJson.Result(await service.GetAsync(current.Require(), current.Member!, ct)))
            .WithMetadata(ContributionOperation.Any("getCapabilities", any));
        reads.MapGet("/profile/export", async (RequestActor current, ProfileEditorService service, CancellationToken ct) =>
        {
            var (fileName, content) = await service.ExportAsync(current.Require(), ct);
            return Results.File(content, "application/json", fileName);
        }).WithMetadata(ContributionOperation.All("getProfileExport", ApiKeyScope.Read));

        api.MapGet("/records", (string? type, string? q, string? cursor, int? limit, RequestActor current, ContributionRecords records, CancellationToken ct) =>
            records.SearchAsync(current.Require(), type, q, cursor, limit, ct))
            .WithMetadata(ContributionOperation.Any("searchRecords", any));
        api.MapGet("/records/{recordId}", (string recordId, RequestActor current, ContributionRecords records, CancellationToken ct) =>
            records.GetAsync(current.Require(), recordId, ct))
            .WithMetadata(ContributionOperation.Any("getRecord", any));
        api.MapGet("/archived-records/{recordId}", async (string recordId, RequestActor current, ArchiveQueries archive, CancellationToken ct) =>
        {
            var view = await archive.GetForContributorAsync(current.Require(), recordId, ct);
            return ApiJson.Result(new JsonObject
            {
                ["id"] = view.RecordId,
                ["type"] = view.Type,
                ["state"] = "archived",
                ["revision"] = view.Revision,
                ["title"] = view.Title,
                ["document"] = view.Document.DeepClone(),
                ["requiresOshash"] = view.RequiresOshash,
                ["reactivationOpen"] = view.ReactivationOpen,
                ["reactivationAvailable"] = !view.ReactivationOpen,
            });
        }).WithMetadata(ContributionOperation.All("getArchivedRecord", Contribute));

        reads.MapPost("/records/resolve", async (HttpContext http, RequestActor current, RecordResolver resolver) =>
            await resolver.ResolveAsync(current.Require(), await EditorInputs.ReadAsync<ResolveInput>(http), http.RequestAborted))
            .WithMetadata(ContributionOperation.Any("resolveRecords", any), new ExemptFromWriteChecksAttribute());
        reads.MapPost("/records/batch", async (HttpContext http, RequestActor current, EditorRecords records) =>
            await records.BatchAsync(current.Require(), await EditorInputs.ReadAsync<string>(http),
                http.Request.Headers.GetCommaSeparatedValues("Prefer").Contains("include-read-proof", StringComparer.OrdinalIgnoreCase), http.RequestAborted))
            .WithMetadata(ContributionOperation.Any("batchRecords", any), new ExemptFromWriteChecksAttribute());
        reads.MapPost("/records/changes", async (HttpContext http, RequestActor current, EditorRecords records) =>
            await records.ChangesAsync(current.Require(), await EditorInputs.ReadAsync<KnownRecord>(http), http.RequestAborted))
            .WithMetadata(ContributionOperation.Any("checkRecords", any), new ExemptFromWriteChecksAttribute());

        // Validation evaluates a proposal like a submission would and returns the preview. It runs in the read snapshot,
        // so it never flags a claim, notifies anyone, or keeps anything (decision record 0048).
        reads.MapPost("/proposals/validate", async (HttpContext http, RequestActor current, ContributionService service, ApiProposals proposals, ContributionApiViews views) =>
        {
            var (body, _) = await ApiJson.ReadAsync<PreviewBody>(http);
            var request = ApiRequestContext.Of(http);
            var inputs = await proposals.ToInputsAsync(Required(body.Items, "items"), request, http.RequestAborted);
            var view = await service.PreviewAsync(current.Require(), inputs, http.RequestAborted, Resolutions(body.Resolutions), flagClaims: false);
            return ApiJson.Result(await views.PreviewAsync(view, Proposals.Parse(inputs), http.RequestAborted));
        }).WithMetadata(ContributionOperation.All("validateProposal", Contribute));
        reads.MapPost("/drafts/{draftId:guid}/validate", async (Guid draftId, HttpContext http, RequestActor current, ContributionService service, DraftService drafts, ContributionApiViews views) =>
        {
            var (body, _) = await ApiJson.ReadAsync<DraftPreviewBody>(http);
            var actor = current.Require();
            var version = Required(body.Version, "version");
            await RequireDraftVersionAsync(drafts, actor, draftId, version, http.RequestAborted);
            var view = await service.PreviewDraftAsync(actor, draftId, version, http.RequestAborted, Resolutions(body.Resolutions), flagClaims: false);
            var stored = await drafts.LoadOwnAsync(actor, draftId, http.RequestAborted);
            return ApiJson.Result(await views.PreviewAsync(view, Proposals.FromJson(stored.Proposal), http.RequestAborted));
        }).WithMetadata(ContributionOperation.All("validateDraft", Contribute | Manage));
        reads.MapPost("/submissions/{submissionId:guid}/validate", async (Guid submissionId, HttpContext http, RequestActor current, ContributionService service, ApiProposals proposals, ContributionApiViews views) =>
        {
            var (body, _) = await ApiJson.ReadAsync<RevisionPreviewBody>(http);
            var actor = current.Require();
            var resolutions = Resolutions(body.Resolutions);
            var (items, revision) = await RevisedItemsAsync(actor, submissionId, Required(body.Revision, "revision"), body.Items, body.RemoveItems, resolutions, http, service, proposals, views);
            var view = await service.PreviewRevisionAsync(actor, submissionId, revision, [.. items.Select(ApiProposals.ToInput)], http.RequestAborted, resolutions, flagClaims: false);
            return ApiJson.Result(await views.PreviewAsync(view, items, http.RequestAborted));
        }).WithMetadata(ContributionOperation.All("validateRevision", Contribute | Manage));

        // Proposals without a draft.
        api.MapPost("/proposals", async (HttpContext http, RequestActor current, ContributionService service, ApiProposals proposals, ContributionApiViews views, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<ProposalBody>(http);
            return await receipts.RunAsync(http, digest, async ct =>
            {
                var inputs = await proposals.ToInputsAsync(Required(body.Items, "items"), ApiRequestContext.Of(http), ct);
                return await KeepingClaimsAsync(async () =>
                    await SubmitWriteAsync(views, await service.SubmitProposalAsync(current.Require(), inputs, ct, Resolutions(body.Resolutions), body.PreviewToken), StatusCodes.Status201Created, ct));
            }, (status, receipt, _) => Task.FromResult(SubmitOrClaimReplay(status, receipt)));
        }).WithMetadata(ContributionOperation.All("submitProposal", Contribute, write: true));

        // Drafts.
        api.MapGet("/drafts", async (RequestActor current, DraftService drafts, CancellationToken ct) =>
            ApiJson.Result(new ApiDraftList([.. (await drafts.ListAsync(current.Require(), ct)).Items.Select(ContributionApiViews.DraftSummaryOf)])))
            .WithMetadata(ContributionOperation.All("listDrafts", Manage));
        api.MapPost("/drafts", async (HttpContext http, RequestActor current, DraftService drafts, ApiProposals proposals, ContributionApiViews views, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<CreateDraftBody>(http);
            return await receipts.RunAsync(http, digest, async ct =>
            {
                var inputs = await proposals.ToInputsAsync(Required(body.Items, "items"), ApiRequestContext.Of(http), ct);
                var draft = await drafts.CreateAsync(current.Require(), inputs, body.ReplaceDraftId, ct);
                return new ApiWrite(StatusCodes.Status201Created, new JsonObject { ["draftId"] = draft.Id }, await views.DraftOfAsync(draft, ct));
            }, async (_, receipt, ct) => await views.DraftAsync(current.Require(), ReceiptGuid(receipt, "draftId"), ct));
        }).WithMetadata(ContributionOperation.All("createDraft", Manage, write: true));
        api.MapGet("/drafts/{draftId:guid}", async (Guid draftId, RequestActor current, ContributionApiViews views, CancellationToken ct) =>
            ApiJson.Result(await views.DraftAsync(current.Require(), draftId, ct)))
            .WithMetadata(ContributionOperation.All("getDraft", Manage));
        api.MapPatch("/drafts/{draftId:guid}", async (Guid draftId, HttpContext http, RequestActor current, DraftService drafts, ApiProposals proposals, ContributionApiViews views, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<UpdateDraftBody>(http);
            var version = Required(body.Version, "version");
            return await receipts.RunAsync(http, digest, async ct =>
            {
                var actor = current.Require();
                var stored = await drafts.LoadOwnAsync(actor, draftId, ct);
                if (stored.Version != version)
                {
                    throw DraftConflict(stored.Version);
                }
                var current0 = Proposals.FromJson(stored.Proposal);
                var patched = await proposals.PatchAsync(current0, body.Items, body.RemoveItems, ApiRequestContext.Of(http), ct);
                ApiRequestContext.Of(http).ServiceRefs = [.. patched.Select(i => i.Ref)];
                var draft = await drafts.UpdateAsync(actor, draftId, version, [.. patched.Select(ApiProposals.ToInput)], ct);
                return new ApiWrite(StatusCodes.Status200OK, new JsonObject { ["draftId"] = draft.Id }, await views.DraftOfAsync(draft, ct));
            }, async (_, receipt, ct) => await views.DraftAsync(current.Require(), ReceiptGuid(receipt, "draftId"), ct));
        }).WithMetadata(ContributionOperation.All("updateDraft", Manage, write: true));
        api.MapDelete("/drafts/{draftId:guid}", async (Guid draftId, int? version, HttpContext http, RequestActor current, DraftService drafts, OperationReceipts receipts) =>
        {
            var required = RequiredQuery(version, "version");
            return await receipts.RunAsync(http, ApiJson.Digest(new JsonObject { ["version"] = required }), async ct =>
            {
                await drafts.DeleteAsync(current.Require(), draftId, ct, required);
                return new ApiWrite(StatusCodes.Status204NoContent, [], null);
            }, (_, _, _) => Task.FromResult<object?>(null));
        }).WithMetadata(ContributionOperation.All("deleteDraft", Manage, write: true));
        api.MapPost("/drafts/{draftId:guid}/submit", async (Guid draftId, HttpContext http, RequestActor current, ContributionService service, DraftService drafts, ContributionApiViews views, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<SubmitDraftBody>(http);
            var version = Required(body.Version, "version");
            return await receipts.RunAsync(http, digest, async ct =>
            {
                await RequireDraftVersionAsync(drafts, current.Require(), draftId, version, ct);
                return await KeepingClaimsAsync(async () =>
                    await SubmitWriteAsync(views, await service.SubmitDraftAsync(current.Require(), draftId, version, body.PreviewToken, requirePreview: false, ct, Resolutions(body.Resolutions)), StatusCodes.Status201Created, ct));
            }, (status, receipt, _) => Task.FromResult(SubmitOrClaimReplay(status, receipt)));
        }).WithMetadata(ContributionOperation.All("submitDraft", Contribute | Manage, write: true));

        // Own submissions.
        api.MapGet("/submissions", async (string? status, string? cursor, int? limit, RequestActor current, SubmissionFeed feed, CancellationToken ct) =>
            ApiJson.Result(await feed.ListAsync(current.Require(), status, cursor, limit, ct)))
            .WithMetadata(ContributionOperation.All("listSubmissions", Manage));
        api.MapGet("/submissions/{submissionId:guid}", async (Guid submissionId, RequestActor current, ContributionApiViews views, CancellationToken ct) =>
            ApiJson.Result(await views.DetailAsync(current.Require(), submissionId, ct)))
            .WithMetadata(ContributionOperation.All("getSubmission", Manage));
        api.MapGet("/submissions/{submissionId:guid}/revisions/{revision:int}", async (Guid submissionId, int revision, RequestActor current, ContributionApiViews views, RevisionComparisonService comparisons, CancellationToken ct) =>
            ApiJson.Result(await views.RevisionAsync(current.Require(), submissionId, revision, comparisons, ct)))
            .WithMetadata(ContributionOperation.All("getSubmissionRevision", Manage));
        api.MapGet("/submission-changes", async (string? checkpoint, string? cursor, int? limit, RequestActor current, SubmissionFeed feed, CancellationToken ct) =>
            ApiJson.Result(await feed.ChangesAsync(current.Require(), checkpoint, cursor, limit, ct)))
            .WithMetadata(ContributionOperation.All("listSubmissionChanges", Manage));
        api.MapPost("/submissions/{submissionId:guid}/revisions", async (Guid submissionId, HttpContext http, RequestActor current, ContributionService service, ApiProposals proposals, ContributionApiViews views, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<RevisionBody>(http);
            var requested = Required(body.Revision, "revision");
            return await receipts.RunAsync(http, digest, async ct =>
            {
                var actor = current.Require();
                var resolutions = Resolutions(body.Resolutions);
                var (items, revision) = await RevisedItemsAsync(actor, submissionId, requested, body.Items, body.RemoveItems, resolutions, http, service, proposals, views);
                // A preview token binds the revision the client previewed; after a merge onto a newer revision it no longer applies.
                var token = revision == requested ? body.PreviewToken : null;
                if (body.PreviewToken is not null && token is null)
                {
                    throw new MetashareException(ErrorKind.Conflict, "preview_outdated",
                        "The submission has a newer revision than the preview. Preview the revision again and confirm it.");
                }
                return await KeepingClaimsAsync(async () =>
                    await SubmitWriteAsync(views, await service.ReviseAsync(actor, submissionId, revision, [.. items.Select(ApiProposals.ToInput)], token, requirePreview: false, ct, resolutions), StatusCodes.Status200OK, ct));
            }, (status, receipt, _) => Task.FromResult(SubmitOrClaimReplay(status, receipt)));
        }).WithMetadata(ContributionOperation.All("reviseSubmission", Contribute | Manage, write: true));
        api.MapPost("/submissions/{submissionId:guid}/withdraw", async (Guid submissionId, HttpContext http, RequestActor current, ContributionService service, ContributionApiViews views, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<WithdrawBody>(http, new WithdrawBody(null));
            return await receipts.RunAsync(http, digest, async ct =>
            {
                var actor = current.Require();
                await service.WithdrawAsync(actor, submissionId, ct, body.Revision);
                return new ApiWrite(StatusCodes.Status200OK, new JsonObject { ["submissionId"] = submissionId }, await views.SummaryAsync(actor, submissionId, ct));
            }, async (_, receipt, ct) => await views.SummaryAsync(current.Require(), ReceiptGuid(receipt, "submissionId"), ct));
        }).WithMetadata(ContributionOperation.All("withdrawSubmission", Manage, write: true));
        api.MapPost("/submissions/{submissionId:guid}/copy-to-draft", async (Guid submissionId, HttpContext http, RequestActor current, ContributionService service, ContributionApiViews views, OperationReceipts receipts) =>
        {
            return await receipts.RunAsync(http, ApiJson.Digest(new JsonObject()), async ct =>
            {
                var draft = await service.CopyToDraftAsync(current.Require(), submissionId, ct);
                return new ApiWrite(StatusCodes.Status201Created, new JsonObject { ["draftId"] = draft.Id }, await views.DraftOfAsync(draft, ct));
            }, async (_, receipt, ct) => await views.DraftAsync(current.Require(), ReceiptGuid(receipt, "draftId"), ct));
        }).WithMetadata(ContributionOperation.All("copySubmissionToDraft", Manage, write: true));
        api.MapGet("/submissions/{submissionId:guid}/comments", async (Guid submissionId, RequestActor current, ContributionApiViews views, CancellationToken ct) =>
            ApiJson.Result(await views.CommentsAsync(current.Require(), submissionId, ct)))
            .WithMetadata(ContributionOperation.All("listComments", Manage));
        api.MapPost("/submissions/{submissionId:guid}/comments", async (Guid submissionId, HttpContext http, RequestActor current, SubmissionCommentService comments, ContributionApiViews views, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<CommentBody>(http);
            return await receipts.RunAsync(http, digest, async ct =>
            {
                var comment = await comments.AddAsync(current.Require(), submissionId, asReviewer: false, new AddCommentRequest(body.Body, body.ParentId, body.Target), ct);
                return new ApiWrite(StatusCodes.Status201Created, new JsonObject { ["submissionId"] = submissionId, ["commentId"] = comment.Id }, ContributionApiViews.CommentOf(comment));
            }, async (_, receipt, ct) =>
            {
                var list = await views.CommentsAsync(current.Require(), ReceiptGuid(receipt, "submissionId"), ct);
                return list.Items.FirstOrDefault(c => c.Id == ReceiptGuid(receipt, "commentId"));
            });
        }).WithMetadata(ContributionOperation.All("addComment", Manage, write: true));

        // Artwork of the member's own work.
        api.MapPost("/images", async (string? purpose, HttpContext http, RequestActor current, ImageStore store, OperationReceipts receipts) =>
        {
            var bytes = await ApiJson.ReadBytesAsync(http.Request, (int)ImageRules.MaxUploadBytes, "image_too_large",
                $"Images can be at most {ImageRules.MaxUploadBytes / (1024 * 1024)} MB.", http.RequestAborted);
            // The purpose is part of the payload: the same bytes for another purpose are a different upload.
            var digest = ApiJson.Digest(new JsonObject { ["purpose"] = purpose, ["image"] = ApiJson.Digest(bytes) });
            return await receipts.RunAsync(http, digest, async ct =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var image = await store.UploadAsync(current.Require(), purpose, stream, ct);
                var receipt = ImageReceipt(image);
                return new ApiWrite(StatusCodes.Status201Created, receipt, await ImageUploadAsync(http, receipt, ct));
            }, async (_, receipt, ct) => await ImageUploadAsync(http, receipt, ct));
        }).WithMetadata(ContributionOperation.All("uploadImage", Contribute, write: true));
        // The storage is resolved inside the handler: a parameter would be bound before the permission filter runs.
        api.MapMethods("/images/{imageId}", ["GET", "HEAD"], async (string imageId, RequestActor current, ImageDelivery delivery, IServiceProvider services, CancellationToken ct) =>
            new StoredImageResult(await delivery.AuthorizeOwnWorkAsync(current.Require(), imageId, thumbnail: false, ct), services.GetRequiredService<IObjectStorage>()))
            .WithMetadata(ContributionOperation.Any("getImage", Contribute | Manage));
        api.MapMethods("/images/{imageId}/thumbnail", ["GET", "HEAD"], async (string imageId, RequestActor current, ImageDelivery delivery, IServiceProvider services, CancellationToken ct) =>
            new StoredImageResult(await delivery.AuthorizeOwnWorkAsync(current.Require(), imageId, thumbnail: true, ct), services.GetRequiredService<IObjectStorage>()))
            .WithMetadata(ContributionOperation.Any("getImageThumbnail", Contribute | Manage));
        api.MapDelete("/images/{imageId}", async (string imageId, HttpContext http, RequestActor current, ImageStore store, OperationReceipts receipts) =>
            await receipts.RunAsync(http, ApiJson.Digest(new JsonObject()), async ct =>
            {
                await store.DiscardAsync(current.Require(), imageId, ct);
                return new ApiWrite(StatusCodes.Status204NoContent, [], null);
            }, (_, _, _) => Task.FromResult<object?>(null)))
            .WithMetadata(ContributionOperation.All("deleteImage", Contribute, write: true));

        // File versions and matches.
        api.MapPost("/match-observations", async (HttpContext http, RequestActor current, MatchObservations observations, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<ObservationBody>(http, includeErrorPath: false);
            if (body.Items is not { Length: >= 1 and <= 50 } items || items.Any(i => i is null || !EditorInputs.IsId(i.VideoId)
                || i.VersionId is not { Length: 10 } || !i.VersionId.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c))
                || !OsHash.IsValid(i.Oshash)))
            {
                throw ApiJson.Invalid("Send 1 to 50 items, each with a video ID, version ID and lowercase OSHash.");
            }
            return await receipts.RunAsync(http, digest, async ct =>
            {
                var statuses = await observations.ObserveAsync(current.Require(), items, ct);
                var result = new JsonObject { ["items"] = new JsonArray([.. statuses.Select(s => new JsonObject { ["status"] = s })]) };
                return new ApiWrite(StatusCodes.Status200OK, result, result);
            }, (_, receipt, _) => Task.FromResult<object?>(receipt));
        }).WithMetadata(ContributionOperation.All("observeMatches", Confirm, write: true));
        api.MapPost("/videos/{videoId}/versions", async (string videoId, HttpContext http, RequestActor current, VersionService versions, ContributionRecords records, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<AddVersionBody>(http);
            return await receipts.RunAsync(http, digest, async ct =>
            {
                AddVersionResult result;
                try
                {
                    result = await versions.AddAsync(current.Require(), videoId, new AddVersionRequest(body.Oshash, body.Label, body.FileSize, body.Width, body.Height, body.DurationSeconds), ct);
                }
                catch (MetashareException ex) when (ex.Code == ProposalEvaluator.HashConflict && ex.Details?.ContainsKey("reportId") == true)
                {
                    // The claim was flagged for reviewers: it is committed with the receipt, and a retry replays the
                    // conflict without a second claim. The receipt keeps identifiers only, never the hash.
                    var conflict = new JsonObject { ["conflict"] = new JsonObject([.. ex.Details!.Select(d => KeyValuePair.Create(d.Key, (JsonNode?)JsonValue.Create(d.Value?.ToString())))]) };
                    return new ApiWrite(StatusCodes.Status409Conflict, conflict, ConflictBody(ex.Details!));
                }
                var status = result.Outcome == "added" ? StatusCodes.Status201Created : StatusCodes.Status200OK;
                return new ApiWrite(status, new JsonObject { ["outcome"] = result.Outcome, ["videoId"] = videoId, ["versionId"] = result.Version.Id }, AddVersionView(result.Outcome, result.Version));
            }, async (status, receipt, ct) => status == StatusCodes.Status409Conflict
                ? ConflictBody(receipt["conflict"]!.AsObject().ToDictionary(d => d.Key, d => (object?)d.Value!.GetValue<string>()))
                : AddVersionView(receipt["outcome"]!.GetValue<string>(), await records.VersionAsync(current.Require(), receipt["videoId"]!.GetValue<string>(), receipt["versionId"]!.GetValue<string>(), ct)));
        }).WithMetadata(ContributionOperation.All("addVersion", Contribute, write: true));
        api.MapPost("/videos/{videoId}/versions/{versionId}/confirmations", async (string videoId, string versionId, HttpContext http, RequestActor current, MatchService matches, ContributionRecords records, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<ConfirmBody>(http);
            var request = ConfirmRequestOf(body);
            return await receipts.RunAsync(http, digest, async ct =>
            {
                var result = await matches.ConfirmAsync(current.Require(), videoId, versionId, request, ct);
                var status = result.Outcome == "confirmed" ? StatusCodes.Status201Created : StatusCodes.Status200OK;
                var receipt = new JsonObject
                {
                    ["outcome"] = result.Outcome,
                    ["filledFields"] = new JsonArray([.. result.FilledFields.Select(f => (JsonNode)JsonValue.Create(f))]),
                    ["videoId"] = videoId,
                    ["versionId"] = versionId,
                };
                return new ApiWrite(status, receipt, new { outcome = result.Outcome, filledFields = result.FilledFields, version = result.Version });
            }, async (_, receipt, ct) => new
            {
                outcome = receipt["outcome"]!.GetValue<string>(),
                filledFields = receipt["filledFields"]!.AsArray().Select(f => f!.GetValue<string>()).ToList(),
                version = await records.VersionAsync(current.Require(), videoId, versionId, ct),
            });
        }).WithMetadata(ContributionOperation.All("confirmMatch", Confirm, write: true));
        api.MapPost("/videos/{videoId}/versions/{versionId}/reports", async (string videoId, string versionId, HttpContext http, RequestActor current, MatchService matches, OperationReceipts receipts) =>
        {
            var (body, digest) = await ApiJson.ReadAsync<ReportBody>(http);
            return await receipts.RunAsync(http, digest, async ct =>
            {
                var result = await matches.ReportAsync(current.Require(), videoId, versionId, new ReportMatchRequest(body.Explanation, body.SuggestedVideoId), ct);
                var receipt = new JsonObject { ["id"] = result.Id, ["outcome"] = result.Outcome };
                return new ApiWrite(result.Outcome == "created" ? StatusCodes.Status201Created : StatusCodes.Status200OK, receipt, receipt);
            }, (_, receipt, _) => Task.FromResult<object?>(receipt));
        }).WithMetadata(ContributionOperation.All("reportMatch", Confirm, write: true));
        api.MapGet("/match-reports", async (string? cursor, int? limit, RequestActor current, MatchService matches, CancellationToken ct) =>
        {
            var size = SubmissionFeed.Limit(limit);
            (DateTimeOffset UpdatedAt, Guid Id)? after = cursor is null ? null : ReportCursor.Read(cursor);
            var rows = (await matches.ListOwnReportsAsync(current.Require(), ct, limit: size + 1, after: after)).Items;
            var page = rows.Take(size).ToList();
            return ApiJson.Result(new ApiMatchReportPage(page, rows.Count > size ? ReportCursor.Issue(page[^1]) : null));
        }).WithMetadata(ContributionOperation.All("listMatchReports", Confirm));
        api.MapGet("/match-reports/{reportId:guid}", async (Guid reportId, RequestActor current, MatchService matches, CancellationToken ct) =>
            ApiJson.Result(await matches.GetOwnReportAsync(current.Require(), reportId, ct)))
            .WithMetadata(ContributionOperation.All("getMatchReport", Confirm));

    }

    /// <summary>
    /// The items of a revision: the patches applied to the submission's items at the revision the client named. When
    /// the submission moved on, the client's change is merged onto the current revision with the shared merge rules;
    /// independent changes combine, and a conflict is a <c>stale_revision</c> with the conflicts and the current revision.
    /// </summary>
    private static async Task<(IReadOnlyList<ProposalItem> Items, int Revision)> RevisedItemsAsync(
        Actor actor, Guid submissionId, int requested, IReadOnlyList<JsonObject?>? patches, IReadOnlyList<string>? removeItems,
        IReadOnlyList<MergeResolution>? resolutions, HttpContext http, ContributionService service, ApiProposals proposals, ContributionApiViews views)
    {
        var ct = http.RequestAborted;
        var submission = await service.LoadOwnRetainedAsync(actor, submissionId, ct);
        if (submission.Status != SubmissionStatuses.Pending)
        {
            throw new MetashareException(ErrorKind.Conflict, "submission_not_open", $"This submission was already {submission.Status}. It can no longer be changed.")
            {
                Details = new Dictionary<string, object?> { ["status"] = submission.Status },
            };
        }
        if (requested > submission.CurrentRevision)
        {
            throw MetashareException.Validation([new FieldError("revision", "unknown_revision", "This submission has no such revision. Send the revision from GET /submissions/{id}.")]);
        }
        var request = ApiRequestContext.Of(http);
        var baseline = await views.ItemsAtAsync(submissionId, requested, ct);
        var patched = await proposals.PatchAsync(baseline, patches, removeItems, request, ct);
        if (requested == submission.CurrentRevision)
        {
            request.ServiceRefs = [.. patched.Select(i => i.Ref)];
            return (patched, requested);
        }
        var current = await views.ItemsAtAsync(submissionId, submission.CurrentRevision, ct);
        ProposalMergeOutcome outcome;
        try
        {
            outcome = ProposalMerge.Merge(baseline, patched, current, resolutions);
        }
        catch (MergeCorrectionException ex)
        {
            throw MetashareException.Validation([new FieldError("resolutions", ex.Code, ex.Message)]);
        }
        if (outcome.Conflicts.Count > 0)
        {
            throw new MetashareException(ErrorKind.Conflict, "stale_revision",
                "This submission has a newer revision that conflicts with your change. Resolve each conflict with resolutions and a new operation ID, or load the submission and send the change again.")
            {
                Details = new Dictionary<string, object?>
                {
                    ["currentRevision"] = submission.CurrentRevision,
                    ["conflicts"] = outcome.Conflicts,
                },
            };
        }
        request.ServiceRefs = [.. outcome.Items.Select(i => i.Ref)];
        return (outcome.Items, submission.CurrentRevision);
    }

    private static async Task<ApiWrite> SubmitWriteAsync(ContributionApiViews views, SubmitResult result, int status, CancellationToken ct)
    {
        var view = await views.SubmitResultAsync(result, ct);
        var receipt = System.Text.Json.JsonSerializer.SerializeToNode(view, ApiJson.Options)!.AsObject();
        return new ApiWrite(status, receipt, receipt.DeepClone());
    }

    /// <summary>The stored outcome in the member order of the original response (the database keeps JSON members sorted).</summary>
    private static ApiSubmitResult? SubmitReplay(JsonObject receipt) => receipt.Deserialize<ApiSubmitResult>(ApiJson.Options);

    /// <summary>
    /// Runs a submission or revision. A refusal that flagged conflicting OSHash claims (decision record 0032) is the
    /// operation's outcome: 409 kept with the receipt and the claims, so a retry replays it without a second claim. The
    /// receipt holds identifiers only: the claims, the holding videos and versions, the client's refs, and field paths.
    /// </summary>
    private static async Task<ApiWrite> KeepingClaimsAsync(Func<Task<ApiWrite>> write)
    {
        try
        {
            return await write();
        }
        catch (MetashareException ex) when (ex.Code == ProposalEvaluator.HashConflict && ex.Details?.ContainsKey("reportId") == true)
        {
            var conflict = JsonSerializer.SerializeToNode(ex.Details, ApiJson.Options)!.AsObject();
            return new ApiWrite(StatusCodes.Status409Conflict, new JsonObject { ["conflict"] = conflict }, ProposalConflictBody(conflict));
        }
    }

    private static object? SubmitOrClaimReplay(int status, JsonObject receipt) =>
        status == StatusCodes.Status409Conflict ? ProposalConflictBody(receipt["conflict"]!.AsObject()) : SubmitReplay(receipt);

    /// <summary>The <c>hash_conflict</c> body of a proposal's flagged claims, built from the receipt in one fixed order for the first attempt and every replay.</summary>
    private static ErrorBody ProposalConflictBody(JsonObject conflict)
    {
        var details = new Dictionary<string, object?>();
        foreach (var key in new[] { "reportId", "videoId", "versionId", "nextStep" })
        {
            if (conflict[key] is JsonValue value)
            {
                details[key] = value.GetValue<string>();
            }
        }
        details["refs"] = conflict["refs"]?.Deserialize<List<string?>>(ApiJson.Options);
        details["claims"] = conflict["claims"]?.Deserialize<List<ConflictClaimItem>>(ApiJson.Options);
        return new ErrorBody(ProposalEvaluator.HashConflict, ConflictClaims.ConflictMessage, null, details);
    }

    /// <summary>One claim of a refused proposal as the API reports it.</summary>
    private sealed record ConflictClaimItem(
        string? Ref,
        string? Field,
        string ReportId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VideoId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VersionId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NextStep);

    private static JsonObject ImageReceipt(UploadedImageView image) => new()
    {
        ["id"] = image.Id,
        ["purpose"] = image.Purpose,
        ["mediaType"] = "image/webp",
        ["width"] = image.Width,
        ["height"] = image.Height,
        ["bytes"] = image.Bytes,
        ["thumbnailWidth"] = image.Thumbnail?.Width,
        ["thumbnailHeight"] = image.Thumbnail?.Height,
        ["heldUntil"] = image.HeldUntil,
    };

    /// <summary>The upload with the member's current image budget.</summary>
    private static async Task<JsonObject> ImageUploadAsync(HttpContext http, JsonObject receipt, CancellationToken ct)
    {
        var usage = await http.RequestServices.GetRequiredService<UnpublishedImageUsage>()
            .UsageAsync(http.RequestServices.GetRequiredService<RequestActor>().Require().MemberId, ct);
        var view = receipt.DeepClone().AsObject();
        foreach (var key in view.Where(p => p.Value is null).Select(p => p.Key).ToList())
        {
            view.Remove(key);
        }
        view["budget"] = new JsonObject
        {
            ["maximum"] = WorkLimits.UnpublishedImageBudgetBytes,
            ["usage"] = usage,
            ["remaining"] = Math.Max(0, WorkLimits.UnpublishedImageBudgetBytes - usage),
        };
        return view;
    }

    private static object AddVersionView(string outcome, VersionView version) => outcome == "exists"
        ? new { outcome, version, nextStep = (string?)"confirm_match" }
        : new { outcome, version, nextStep = (string?)null };

    /// <summary>
    /// Per-detail consent: a technical detail may be sent only when its consent flag is true, so a client can never
    /// share a value the member did not agree to share.
    /// </summary>
    /// <summary>
    /// The <c>hash_conflict</c> error body of a flagged claim, the same on the first attempt and on a replay. The
    /// receipt's <c>jsonb</c> does not keep key order, so the details are written in one fixed order.
    /// </summary>
    private static ErrorBody ConflictBody(IReadOnlyDictionary<string, object?> details) =>
        new(ProposalEvaluator.HashConflict, ConflictClaims.ConflictMessage, null,
            new[] { "reportId", "videoId", "versionId", "nextStep" }.Where(details.ContainsKey).ToDictionary(k => k, k => details[k]));

    private static ConfirmMatchRequest ConfirmRequestOf(ConfirmBody body)
    {
        if (body.Consent is not { FileSize: { } sizeConsent, Resolution: { } resolutionConsent, DurationSeconds: { } durationConsent })
        {
            throw MetashareException.Validation([new FieldError("consent", "required",
                "Ask the member which technical details to share and send consent with fileSize, resolution, and durationSeconds.")]);
        }
        var errors = new FieldErrors();
        if (body.FileSize is not null && !sizeConsent)
        {
            errors.Add("fileSize", "consent_required", "Send the file size only when the member agreed to share it.");
        }
        if ((body.Width is not null || body.Height is not null) && !resolutionConsent)
        {
            errors.Add("width", "consent_required", "Send the resolution only when the member agreed to share it.");
        }
        if (body.DurationSeconds is not null && !durationConsent)
        {
            errors.Add("durationSeconds", "consent_required", "Send the duration only when the member agreed to share it.");
        }
        errors.ThrowIfAny();
        var any = body.FileSize is not null || body.Width is not null || body.Height is not null || body.DurationSeconds is not null;
        return new ConfirmMatchRequest(any, body.FileSize, body.Width, body.Height, body.DurationSeconds);
    }

    private static IReadOnlyList<MergeResolution>? Resolutions(IReadOnlyList<ApiResolution?>? resolutions)
    {
        if (resolutions is null)
        {
            return null;
        }
        var errors = new FieldErrors();
        var result = new List<MergeResolution>();
        for (var i = 0; i < resolutions.Count; i++)
        {
            var resolution = resolutions[i];
            var path = $"resolutions[{i}]";
            if (resolution is null || !Proposals.IsValidRef(resolution.Ref))
            {
                errors.Add($"{path}.ref", "required", "Name the record of the conflict with its ref.");
                continue;
            }
            ResolutionChoice? choice = resolution.Choice switch
            {
                "current" => ResolutionChoice.Current,
                "proposed" => ResolutionChoice.Draft,
                "correction" => ResolutionChoice.Correction,
                _ => null,
            };
            if (choice is null)
            {
                errors.Add($"{path}.choice", "invalid_choice", "Choose current, proposed, or correction.");
                continue;
            }
            result.Add(new MergeResolution(resolution.Ref!, resolution.Field, resolution.Item, choice.Value, resolution.Value?.DeepClone()));
        }
        errors.ThrowIfAny();
        return result;
    }

    private static T Required<T>(T? value, string field)
        where T : class =>
        value ?? throw MetashareException.Validation([new FieldError(field, "required", $"Send {field}.")]);

    /// <summary>A required query parameter. A missing or invalid one is a malformed request, 400 like any other bad parameter.</summary>
    private static int RequiredQuery(int? value, string name) =>
        value is { } number && number >= 1
            ? number
            : throw new MetashareException(ErrorKind.BadRequest, "invalid_request", "Correct the request parameters.",
                [new FieldError(name, "required", $"Send the query parameter {name}, a number from 1.")]);

    private static int Required(int? value, string field) =>
        value is { } number && number >= 1
            ? number
            : throw MetashareException.Validation([new FieldError(field, "required", $"Send {field}, a number from 1.")]);

    private static Guid ReceiptGuid(JsonObject receipt, string key) => Guid.Parse(receipt[key]!.GetValue<string>());

    /// <summary>An outdated draft version is always refused, with the current version to reload.</summary>
    private static async Task RequireDraftVersionAsync(DraftService drafts, Actor actor, Guid draftId, int version, CancellationToken cancellationToken)
    {
        var stored = await drafts.LoadOwnAsync(actor, draftId, cancellationToken);
        if (stored.Version != version)
        {
            throw DraftConflict(stored.Version);
        }
    }

    private static MetashareException DraftConflict(int current) =>
        new(ErrorKind.Conflict, "draft_conflict", "This draft changed in the meantime. Read the draft and send the same change again.")
        {
            Details = new Dictionary<string, object?> { ["currentVersion"] = current },
        };
}
