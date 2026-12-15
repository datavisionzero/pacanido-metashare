using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;

namespace Metashare.Core.Tests;

/// <summary>
/// M3-05 as pure rules: the OSHash format and reference computation, the 131,072-byte minimum, optional technical
/// details, the limit of 100 versions per video, and version removals in proposals. Every hash here is synthetic.
/// </summary>
public sealed class HashRulesTests
{
    [Theory]
    [Trait("Case", "M3-05")]
    [InlineData("0000000000000001", true)]
    [InlineData("00000000000000ab", true)]
    [InlineData("ffffffffffffffff", true)]
    [InlineData("1", false)]
    [InlineData("00000000000000AB", false)]
    [InlineData("0x00000000000001", false)]
    [InlineData("000000000000000-", false)]
    [InlineData("", false)]
    public void Leading_zeros_are_part_of_the_hash_and_malformed_values_are_rejected(string value, bool valid) =>
        Assert.Equal(valid, OsHash.IsValid(value));

    [Fact]
    [Trait("Case", "M3-05")]
    public void Formatting_keeps_sixteen_lowercase_digits_with_leading_zeros()
    {
        Assert.Equal("0000000000000000", OsHash.Format(0));
        Assert.Equal("00000000000000ab", OsHash.Format(0xab));
        Assert.Equal("ffffffffffffffff", OsHash.Format(ulong.MaxValue));
        Assert.True(OsHash.IsValid(OsHash.Format(0x1234)));
    }

    [Fact]
    [Trait("Case", "M3-05")]
    public async Task The_reference_computation_needs_at_least_131072_bytes()
    {
        Assert.Equal(131_072, OsHash.MinimumFileSize);
        Assert.Null(await OsHash.ComputeAsync(new MemoryStream(new byte[OsHash.MinimumFileSize - 1]), TestContext.Current.CancellationToken));

        // An all-zero file hashes to its size alone: 131,072 = 0x20000, written with leading zeros.
        Assert.Equal("0000000000020000", await OsHash.ComputeAsync(new MemoryStream(new byte[OsHash.MinimumFileSize]), TestContext.Current.CancellationToken));

        // The first word of the head block and the last word of the tail block are added little-endian, modulo 2^64.
        var bytes = new byte[OsHash.MinimumFileSize + 8];
        bytes[0] = 0x01;
        bytes[^8] = 0x02;
        bytes[^1] = 0x80;
        var expected = unchecked((ulong)bytes.Length + 0x01UL + 0x8000000000000002UL);
        Assert.Equal(OsHash.Format(expected), await OsHash.ComputeAsync(new MemoryStream(bytes), TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The same vectors as the browser calculation in <c>web/src/lib/oshash.test.ts</c>, so the web app and the reference
    /// computation agree.
    /// </summary>
    [Theory]
    [Trait("Case", "M5-04")]
    [InlineData(131_072, 0, "000000000001c000")]
    [InlineData(200_000, 1, "e19d5212c9812cd6")]
    [InlineData(131_072, 2, "60a0df1f5fa1c000")]
    [InlineData(1_000_003, 3, "3f7fc000408ee243")]
    public async Task The_reference_computation_matches_the_browser_vectors(int size, int pattern, string expected)
    {
        var bytes = new byte[size];
        for (var i = 0; i < size; i++)
        {
            bytes[i] = pattern switch
            {
                0 => 0xff,
                1 => (byte)(i % 251),
                2 => (byte)((i * 7 + 3) % 256),
                _ => (byte)((i * 31L) % 256),
            };
        }
        Assert.Equal(expected, await OsHash.ComputeAsync(new MemoryStream(bytes), TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Case", "M3-05")]
    public void Technical_details_are_optional_and_a_file_size_below_the_minimum_is_rejected()
    {
        Assert.Empty(VersionRules.Validate("0000000000000001", null, null, null, null, null).Issues);
        Assert.Empty(VersionRules.Validate("0000000000000001", "1080p", OsHash.MinimumFileSize, 1920, 1080, 5400.5).Issues);
        Assert.Equal([("fileSize", "file_too_small")],
            VersionRules.Validate("0000000000000001", null, OsHash.MinimumFileSize - 1, null, null, null).Issues.Select(i => (i.Field!, i.Code)));
        Assert.Equal([("fileSize", "out_of_range"), ("width", "out_of_range"), ("durationSeconds", "out_of_range")],
            VersionRules.ValidateDetails(0, 0, 1080, double.NaN).Select(i => (i.Field!, i.Code)));
        Assert.Equal([("oshash", "invalid_oshash")],
            VersionRules.Validate("00000000000000AB", null, null, null, null, null).Issues.Select(i => (i.Field!, i.Code)));
        Assert.Equal([("oshash", "required")], VersionRules.Validate(" ", null, null, null, null, null).Issues.Select(i => (i.Field!, i.Code)));
    }

    [Fact]
    [Trait("Case", "M3-05")]
    public void A_video_holds_at_most_one_hundred_versions_counted_after_the_whole_operation()
    {
        Assert.Equal(100, VersionLimit.Maximum);
        Assert.True(VersionLimit.Fits(99, 1));
        Assert.False(VersionLimit.Fits(100, 1));
        // Confirming an existing match adds nothing, so it fits at the limit.
        Assert.True(VersionLimit.Fits(100, 0));
        // A merge that would exceed the limit is blocked; a removal in the same operation makes room.
        Assert.False(VersionLimit.Fits(60, 41));
        Assert.True(VersionLimit.Fits(100, 1, removed: 1));
        Assert.False(VersionLimit.Fits(100, 2, removed: 1));
    }

    [Fact]
    [Trait("Case", "M3-05")]
    public void Version_removals_belong_to_video_edits_and_survive_a_round_trip()
    {
        static ProposalItemInput Edit(JsonArray removed, string type = "video", string action = "edit") =>
            new("v-1", type, action, action == "edit" ? 2 : null, new JsonObject { ["title"] = "Relay notes" }, RemovedVersions: removed);

        var items = Proposals.Parse([Edit(["ver-1", "ver-2"])]);
        Assert.Equal(["ver-1", "ver-2"], items[0].RemovedVersions!.Select(v => v!.GetValue<string>()));
        var copy = Proposals.FromJson(Proposals.ToJson(items).ToJsonString());
        Assert.Equal(["ver-1", "ver-2"], copy[0].RemovedVersions!.Select(v => v!.GetValue<string>()));

        Assert.Equal("not_allowed", Field(() => Proposals.Parse([Edit(["ver-1"], action: "create")])));
        Assert.Equal("not_allowed", Field(() => Proposals.Parse([Edit(["ver-1"], type: "studio")])));
        Assert.Equal("invalid_type", Field(() => Proposals.Parse([Edit([1])])));
        Assert.Equal("invalid_type", Field(() => Proposals.Parse([Edit(["bad id"])])));
        Assert.Equal("duplicate_version", Field(() => Proposals.Parse([Edit(["ver-1", "ver-1"])])));
        var tooMany = new JsonArray([.. Enumerable.Range(0, VersionLimit.Maximum + 1).Select(i => (JsonNode)JsonValue.Create($"ver-{i}"))]);
        Assert.Equal("too_many_items", Field(() => Proposals.Parse([Edit(tooMany)])));
        Assert.Equal(MergeFieldKind.Collection, MergeSchema.ProposalItem.For("removedVersions").Kind);
    }

    private static string Field(Action parse)
    {
        var error = Assert.Single(Assert.Throws<MetashareException>(parse).Fields);
        Assert.Equal("items[0].removedVersions", error.Field);
        return error.Code;
    }
}

/// <summary>M3-08 in the review policy: losing the last valid version always needs a Moderator or Administrator.</summary>
public sealed class LastVersionPolicyTests
{
    private static ReviewRoute Route(ReviewSubject subject, Role role, bool direct = true, bool auto = true) =>
        ReviewPolicy.Decide(new ReviewPolicyInput(subject, role, direct, auto, 24,
            ActionKinds: [ReviewActionKinds.CatalogEdit, ReviewActionKinds.LossOfLastValidVersion]));

    [Theory]
    [Trait("Case", "M3-08")]
    [InlineData(Role.Contributor)]
    [InlineData(Role.TrustedContributor)]
    public void Contributors_and_trusted_contributors_always_wait_for_a_decision(Role role) =>
        Assert.Equal((ReviewRouteKind.ManualDecision, ReviewReasons.ActionRequiresDecision),
            (Route(ReviewSubject.NewProposal, role).Kind, Route(ReviewSubject.NewProposal, role).Reason));

    [Theory]
    [Trait("Case", "M3-08")]
    [InlineData(Role.Moderator)]
    [InlineData(Role.Administrator)]
    public void A_moderator_carrying_out_the_change_makes_the_decision_but_queued_work_still_needs_one(Role role)
    {
        Assert.Equal(ReviewRouteKind.PublishDirectly, Route(ReviewSubject.NewProposal, role).Kind);
        // The direct publication setting still governs the catalog edit itself.
        Assert.Equal(ReviewRouteKind.ManualDecision, Route(ReviewSubject.NewProposal, role, direct: false).Kind);
        Assert.Equal((ReviewRouteKind.ManualDecision, ReviewReasons.ActionRequiresDecision),
            (Route(ReviewSubject.QueuedWork, role).Kind, Route(ReviewSubject.QueuedWork, role).Reason));
        Assert.True(ReviewActionKinds.RequiresDecisionFor(ReviewActionKinds.Archival, role, ReviewSubject.NewProposal));
    }
}
