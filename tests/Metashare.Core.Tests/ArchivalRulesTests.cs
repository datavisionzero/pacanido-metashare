using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;

namespace Metashare.Core.Tests;

/// <summary>The pure rules behind archival requests, reactivation, reassignment, and archive retention (decision record 0019).</summary>
public sealed class ArchivalRulesTests
{
    private static readonly DateTimeOffset ArchivedAt = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    [Trait("Case", "M3-09")]
    public void Parses_archival_reactivation_and_reassignment_items_and_round_trips_them()
    {
        var items = Proposals.Parse(
        [
            new ProposalItemInput("videoarchive0001", "video", "archive", null, null, Explanation: "Duplicate upload of another video."),
            new ProposalItemInput("studioarchived01", "studio", "reactivate", 4, new JsonObject { ["name"] = "North" }),
            new ProposalItemInput("videotarget00001", "video", "reassign", null, null, [new JsonObject { ["oshash"] = "5e70000000000000a" }], "It is the trailer."),
        ]);

        Assert.Equal([ProposalAction.Archive, ProposalAction.Reactivate, ProposalAction.Reassign], items.Select(i => i.Action));
        Assert.Equal(["archive", "reactivate", "reassign"], items.Select(i => i.Action.ToWire()));
        var copy = Proposals.FromJson(Proposals.ToJson(items).ToJsonString());
        Assert.Equal(items.Select(i => (i.Ref, i.Action, i.BaseRevision, i.Explanation)), copy.Select(i => (i.Ref, i.Action, i.BaseRevision, i.Explanation)));
        Assert.True(ProposalAction.Reactivate.LocksRecord());
        Assert.False(ProposalAction.Archive.LocksRecord());
        Assert.True(ProposalAction.Reassign.IsStandaloneRequest());
        Assert.All(new[] { ProposalAction.Edit, ProposalAction.Reactivate, ProposalAction.Archive, ProposalAction.Reassign }, a => Assert.True(a.NamesExistingRecord()));
        Assert.False(ProposalAction.Create.NamesExistingRecord());
    }

    [Fact]
    [Trait("Case", "M3-09")]
    public void Rejects_malformed_requests_with_item_paths()
    {
        var ex = Assert.Throws<MetashareException>(() => Proposals.Parse(
        [
            new ProposalItemInput("v1", "video", "archive", 3, null),
            new ProposalItemInput("v2", "video", "archive", null, new JsonObject { ["title"] = "Changed" }),
            new ProposalItemInput("v3", "video", "archive", null, null, [new JsonObject { ["oshash"] = "5e70000000000000b" }]),
            new ProposalItemInput("s4", "studio", "reassign", null, null, [new JsonObject { ["oshash"] = "5e70000000000000c" }]),
            new ProposalItemInput("v5", "video", "reassign", null, null),
            new ProposalItemInput("v6", "video", "reactivate", null, null),
            new ProposalItemInput("v7", "video", "reactivate", 2, null, RemovedVersions: ["ver1"]),
        ]));

        Assert.Equal(
            [
                ("items[0].baseRevision", "not_allowed"), ("items[1].document", "not_allowed"), ("items[2].versions", "not_allowed"),
                ("items[3].type", "invalid_type"), ("items[3].versions", "not_allowed"), ("items[4].versions", "required"), ("items[5].baseRevision", "required"),
                ("items[6].removedVersions", "not_allowed"),
            ],
            ex.Fields.Select(f => (f.Field, f.Code)));
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public void Requests_and_reactivations_always_need_a_manual_decision_even_from_trusted_roles()
    {
        static ProposalItem Item(ProposalAction action) => new("r1", RecordType.Studio, action, null, []);

        Assert.Equal([ReviewActionKinds.CatalogEdit], ReviewActionKinds.ForItems([Item(ProposalAction.Create), Item(ProposalAction.Edit)]));
        Assert.Equal([ReviewActionKinds.Archival], ReviewActionKinds.ForItems([Item(ProposalAction.Archive)]));
        Assert.Equal([ReviewActionKinds.Reassignment], ReviewActionKinds.ForItems([Item(ProposalAction.Reassign)]));
        Assert.Equal([ReviewActionKinds.CatalogEdit, ReviewActionKinds.Reactivation], ReviewActionKinds.ForItems([Item(ProposalAction.Reactivate), Item(ProposalAction.Create)]));

        foreach (var action in new[] { ProposalAction.Archive, ProposalAction.Reassign, ProposalAction.Reactivate })
        {
            foreach (var role in new[] { Role.TrustedContributor, Role.Moderator, Role.Administrator })
            {
                var route = ReviewPolicy.Decide(new ReviewPolicyInput(ReviewSubject.NewProposal, role, true, true, 24,
                    ActionKinds: ReviewActionKinds.ForItems([Item(action)])));
                Assert.True(route.IsManual, $"{action} by {role}");
            }
        }
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public void Links_to_archived_records_count_only_when_the_proposal_reactivates_them()
    {
        static JsonObject Video(string studio) => new() { ["title"] = "Relay", ["studioIds"] = new JsonArray(studio) };
        var catalog = new Dictionary<string, KnownRecord>
        {
            ["studioarchived01"] = new(RecordType.Studio, KnownRecord.Archived),
        };

        var blocked = ReferenceRules.Check([new ReferencedItem("new-video", RecordType.Video, ProposalAction.Create, Video("studioarchived01"))], catalog);
        Assert.Equal(("new-video", "studioIds[0]", ReferenceRules.ArchivedReference), blocked.Select(i => (i.Ref, i.Issue.Field!, i.Issue.Code)).Single());
        Assert.Contains("reactivation", blocked.Single().Issue.Message, StringComparison.Ordinal);

        var reactivated = ReferenceRules.Check(
        [
            new ReferencedItem("new-video", RecordType.Video, ProposalAction.Create, Video("studioarchived01")),
            new ReferencedItem("studioarchived01", RecordType.Studio, ProposalAction.Reactivate, new JsonObject { ["name"] = "North" }),
        ], catalog);
        Assert.Empty(reactivated);
    }

    [Fact]
    [Trait("Case", "M3-11")]
    public void Retention_zero_keeps_records_and_a_positive_value_sets_a_fixed_deadline()
    {
        Assert.Null(ArchiveRetention.DeadlineFor(ArchivedAt, 0));
        var deadline = ArchiveRetention.DeadlineFor(ArchivedAt, 30);
        Assert.Equal(ArchivedAt.AddDays(30), deadline);

        Assert.Equal(ArchiveCleanupStep.Keep, ArchiveRetention.Due(null, ArchivedAt.AddYears(50), hasDeferringRequest: false));
        Assert.Equal(ArchiveCleanupStep.Keep, ArchiveRetention.Due(deadline, ArchivedAt.AddDays(29), hasDeferringRequest: false));
        Assert.Equal(ArchiveCleanupStep.Defer, ArchiveRetention.Due(deadline, ArchivedAt.AddDays(30), hasDeferringRequest: true));
        // Downtime past the deadline: the deletion still runs once when the worker returns.
        Assert.Equal(ArchiveCleanupStep.Delete, ArchiveRetention.Due(deadline, ArchivedAt.AddDays(400), hasDeferringRequest: false));

        Assert.False(ArchiveRetention.IsExpired(null, ArchivedAt.AddYears(50)));
        Assert.False(ArchiveRetention.IsExpired(deadline, ArchivedAt.AddDays(29)));
        Assert.True(ArchiveRetention.IsExpired(deadline, ArchivedAt.AddDays(30)));
    }
}
