using System.Net;
using Metashare.Core.Errors;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data;
using Metashare.Server.Features.Archive;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>
/// The archival primitive with cause <c>manual</c>, called through dependency injection because manual archival has no
/// endpoint until a later strand: the record leaves every published read, its hashes stay reserved with their
/// confirmations, other open edits close with a notice, and competing archivals produce exactly one.
/// </summary>
public sealed class ArchiveServiceTests(PostgresFixture postgres)
{
    // Distinct titles: archived records take part in duplicate checks, so similar ones would need an explanation.
    private static readonly string[] Titles = ["Granite harbor", "Velvet orchard", "Copper meadow", "Silent quarry", "Amber tundra"];

    private static async Task<ArchivalResult> ArchiveAsync(TestShare share, string recordId, Guid actingMemberId, string reason = "A duplicate of another video.")
    {
        await using var scope = share.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MetashareDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await scope.ServiceProvider.GetRequiredService<ArchiveService>()
            .ArchiveAsync(new ArchivalRequest(recordId, ArchiveCauses.Manual, reason, actingMemberId), CancellationToken.None);
        await transaction.CommitAsync();
        return result;
    }

    [Fact]
    public async Task Manual_archival_hides_the_record_keeps_its_hashes_reserved_and_closes_other_open_edits()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Harbor lights" }),
            M2Scenario.Create("b", "video", new { title = "Quiet pier" }));
        var hash = HashScenario.Hash(100);
        var versionId = await world.Carla.AddVersionAsync(ids["a"], hash);
        await world.Cleo.ConfirmAsync(ids["a"], versionId);
        var open = await world.Cleo.SubmitForReviewAsync(
            M2Scenario.Edit(ids["a"], "video", 1, new { title = "Harbor lights (1951)" }),
            M2Scenario.Edit(ids["b"], "video", 1, new { title = "Quiet pier (1953)" }));

        var result = await ArchiveAsync(share, ids["a"], world.Admin.Id());
        Assert.Equal([open], result.ClosedSubmissionIds);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["a"]));
        Assert.Equal("manual|A duplicate of another video.", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT cause || '|' || reason FROM record_archivals WHERE record_id = '{ids["a"]}' AND ended_at IS NULL"));
        Assert.Equal("closed", (await world.Cleo.OwnAsync(open))["status"]!.GetValue<string>());
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Single(await world.Cleo.NoticesAsync("submission_closed", open));

        // Invisible to readers and lookups, but the association stays live and reserves the hash.
        Assert.Null(await world.Reader.VisibleVersionsAsync(ids["a"]));
        Assert.False(await HashScenario.ResolvesAsync(api, hash));
        Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, await HashScenario.LiveAssociationAsync(share, hash)));
        var (status, _, error) = await world.Carla.AddVersionAsync(ids["b"], new { oshash = hash });
        Assert.Equal((HttpStatusCode.Conflict, "hash_reserved"), (status, error!.Code));
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("c", "video", new { title = "Tin soldier" }, versions: new[] { new { oshash = hash } }));
        Assert.Contains((await world.Carla.PreviewAsync(draft)).Errors, e => e.Code == "hash_reserved");
        Assert.Equal("match_not_found", (await M2Scenario.ExpectErrorAsync(await world.Reader.TryConfirmAsync(ids["a"], versionId), HttpStatusCode.NotFound)).Code);

        // A second archival of the same record fails; archival needs the caller's transaction.
        var again = await Assert.ThrowsAsync<MetashareException>(() => ArchiveAsync(share, ids["a"], world.Admin.Id()));
        Assert.Equal(ArchiveService.AlreadyArchived, again.Code);
        await using (var scope = share.Services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<ArchiveService>()
                .ArchiveLockedAsync(new ArchivalRequest(ids["b"], ArchiveCauses.Manual, "No transaction.", world.Admin.Id()), CancellationToken.None));
        }
        var blank = await Assert.ThrowsAsync<MetashareException>(() => ArchiveAsync(share, ids["b"], world.Admin.Id(), " "));
        Assert.Equal(ErrorKind.Validation, blank.Kind);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["b"]));
    }

    [Fact]
    public async Task Competing_archivals_of_one_record_store_exactly_one()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        for (var round = 0; round < 5; round++)
        {
            var id = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = Titles[round] })))["a"];
            var outcomes = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
            {
                try
                {
                    await ArchiveAsync(share, id, world.Admin.Id());
                    return "archived";
                }
                catch (MetashareException ex)
                {
                    return ex.Code;
                }
            }));
            Assert.Equal(["archived", ArchiveService.AlreadyArchived, ArchiveService.AlreadyArchived], outcomes.Order(StringComparer.Ordinal));
            Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM record_archivals WHERE record_id = '{id}'"));
        }
    }
}
