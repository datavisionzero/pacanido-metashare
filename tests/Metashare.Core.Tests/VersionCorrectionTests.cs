using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;

namespace Metashare.Core.Tests;

/// <summary>
/// M3-08 as pure rules: corrections of published file versions in proposals. They are validated like new versions,
/// keep the values their author started from, and merge field by field with the published version.
/// </summary>
public sealed class VersionCorrectionTests
{
    private static readonly VersionValues Published = new("Theatrical cut", 734_003_200, 1920, 1080, 5400.5);

    private static VersionCorrection Parse(JsonObject raw)
    {
        var (correction, issues) = VersionCorrections.Validate(raw);
        Assert.Empty(issues);
        return correction!;
    }

    private static IReadOnlyList<(string Code, string? Field)> Issues(JsonObject raw) =>
        [.. VersionCorrections.Validate(raw).Issues.Select(i => (i.Code, i.Field))];

    [Fact]
    [Trait("Case", "M3-08")]
    public void Values_follow_the_rules_of_new_versions_and_null_clears_a_value()
    {
        Assert.Contains(("length", "label"), Issues(new JsonObject { ["versionId"] = "v1", ["label"] = new string('x', 101) }));
        Assert.Empty(Issues(new JsonObject { ["versionId"] = "v1", ["label"] = new string('x', 100) }));
        Assert.Contains(("file_too_small", "fileSize"), Issues(new JsonObject { ["versionId"] = "v1", ["fileSize"] = 131_071 }));
        Assert.Empty(Issues(new JsonObject { ["versionId"] = "v1", ["fileSize"] = 131_072 }));
        Assert.Contains(("out_of_range", "width"), Issues(new JsonObject { ["versionId"] = "v1", ["width"] = 0, ["height"] = 1080 }));
        Assert.Contains(("out_of_range", "durationSeconds"), Issues(new JsonObject { ["versionId"] = "v1", ["durationSeconds"] = -1 }));
        Assert.Contains(("incomplete_resolution", "height"), Issues(new JsonObject { ["versionId"] = "v1", ["width"] = 1280 }));
        Assert.Contains(("invalid_type", "fileSize"), Issues(new JsonObject { ["versionId"] = "v1", ["fileSize"] = "big" }));
        Assert.Contains(("unknown_field", "oshash"), Issues(new JsonObject { ["versionId"] = "v1", ["oshash"] = "0000000000000001", ["label"] = "x" }));
        Assert.Contains(("no_changes", ""), Issues(new JsonObject { ["versionId"] = "v1" }));

        var clearing = Parse(new JsonObject { ["versionId"] = "v1", ["label"] = "  ", ["width"] = null, ["height"] = null });
        var applied = VersionCorrections.Apply(Published, clearing);
        Assert.Equal((null, null, null, 734_003_200L), (applied.Label, applied.Width, applied.Height, applied.FileSize));
        Assert.Equal(["label", "resolution"], VersionCorrections.ChangedFields(Published, clearing));
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public void Proposals_accept_corrections_only_on_video_edits_without_deleting_the_same_version()
    {
        static ProposalItemInput Item(string type, string action, JsonArray corrections, JsonArray? removed = null) =>
            new("abc", type, action, action == "create" ? null : 1, new JsonObject(), RemovedVersions: removed, VersionCorrections: corrections);
        JsonArray One() => [new JsonObject { ["versionId"] = "v1", ["label"] = "Director's cut" }];

        var parsed = Assert.Single(Proposals.Parse([Item("video", "edit", One())]));
        Assert.Equal("v1", VersionCorrections.VersionIdOf(parsed.VersionCorrections![0]));
        Assert.Equal(parsed.VersionCorrections.ToJsonString(), Proposals.FromJson(Proposals.ToJson([parsed]).ToJsonString())[0].VersionCorrections!.ToJsonString());

        string Code(ProposalItemInput input) => Assert.Single(Assert.Throws<MetashareException>(() => Proposals.Parse([input])).Fields).Code;
        Assert.Equal("not_allowed", Code(Item("person", "edit", One())));
        Assert.Equal("not_allowed", Code(Item("video", "reactivate", One())));
        Assert.Equal("duplicate_version", Code(Item("video", "edit", [new JsonObject { ["versionId"] = "v1", ["label"] = "a" }, new JsonObject { ["versionId"] = "v1", ["label"] = "b" }])));
        Assert.Equal("invalid_type", Code(Item("video", "edit", [JsonValue.Create("v1")])));
        Assert.Equal("version_removed_and_corrected", Code(Item("video", "edit", One(), [JsonValue.Create("v1")])));
        Assert.Equal(MergeFieldKind.Collection, MergeSchema.ProposalItem.For(VersionCorrections.Member).Kind);
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public void Independent_changes_combine_and_identical_changes_apply_once()
    {
        var correction = Parse(new JsonObject
        {
            ["versionId"] = "v1",
            ["label"] = "Director's cut",
            ["durationSeconds"] = 5460,
            ["previous"] = new JsonObject { ["label"] = "Theatrical cut", ["durationSeconds"] = 5400.5 },
        });

        // Another change of the file size meanwhile is independent: the correction still applies.
        var merged = VersionCorrections.Merge("vid", correction, Published with { FileSize = 734_003_201 });
        Assert.Empty(merged.Conflicts);
        Assert.Equal(["label", "durationSeconds"], merged.Correction!.Changes.Keys);

        // The same duration was published meanwhile: it applies once, and only the label remains to change.
        var identical = VersionCorrections.Merge("vid", correction, Published with { DurationSeconds = 5460 });
        Assert.Empty(identical.Conflicts);
        Assert.Equal(["label"], identical.Correction!.Changes.Keys);
        Assert.Equal("Theatrical cut", identical.Correction.Previous["label"]!.GetValue<string>());

        // Everything already published: nothing remains.
        Assert.Null(VersionCorrections.Merge("vid", correction, Published with { Label = "Director's cut", DurationSeconds = 5460 }).Correction);

        // Without previous values the published values are the base, and the result is rebased on them.
        var unbased = VersionCorrections.Merge("vid", Parse(new JsonObject { ["versionId"] = "v1", ["label"] = "Extended" }), Published);
        Assert.Equal("Theatrical cut", unbased.Correction!.Previous["label"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public void Different_changes_to_the_same_field_conflict_until_resolved()
    {
        var correction = Parse(new JsonObject
        {
            ["versionId"] = "v1",
            ["label"] = "Director's cut",
            ["width"] = 3840,
            ["height"] = 2160,
            ["previous"] = new JsonObject { ["label"] = "Theatrical cut", ["width"] = 1920, ["height"] = 1080 },
        });
        var current = Published with { Label = "Extended cut" };
        var conflict = Assert.Single(VersionCorrections.Merge("vid", correction, current).Conflicts);
        Assert.Equal(("vid", "versionCorrections", "v1.label", MergeConflictKind.BothChanged), (conflict.Ref, conflict.Field, conflict.Item, conflict.Kind));
        Assert.Equal(("Theatrical cut", "Director's cut", "Extended cut"),
            (conflict.Base!.GetValue<string>(), conflict.Draft!.GetValue<string>(), conflict.Current!.GetValue<string>()));

        MergeResolution Resolve(ResolutionChoice choice, JsonNode? value = null) => new("vid", "versionCorrections", "v1.label", choice, value);
        var kept = VersionCorrections.Merge("vid", correction, current, [Resolve(ResolutionChoice.Current)]);
        Assert.Equal((0, false), (kept.Conflicts.Count, kept.Correction!.Changes.ContainsKey("label")));
        var mine = VersionCorrections.Merge("vid", correction, current, [Resolve(ResolutionChoice.Draft)]);
        Assert.Equal("Director's cut", mine.Correction!.Changes["label"]!.GetValue<string>());
        Assert.Equal("Extended cut", mine.Correction.Previous["label"]!.GetValue<string>());
        var other = VersionCorrections.Merge("vid", correction, current, [Resolve(ResolutionChoice.Correction, "Final cut")]);
        Assert.Equal("Final cut", other.Correction!.Changes["label"]!.GetValue<string>());
        Assert.Equal("invalid_correction", Assert.Throws<MergeCorrectionException>(() =>
            VersionCorrections.Merge("vid", correction, current, [Resolve(ResolutionChoice.Correction, new string('x', 101))])).Code);

        // A value filled while the correction waited (the field was empty) conflicts as well.
        var filling = Parse(new JsonObject { ["versionId"] = "v1", ["durationSeconds"] = 60, ["previous"] = new JsonObject { ["durationSeconds"] = null } });
        Assert.Equal("v1.durationSeconds", Assert.Single(VersionCorrections.Merge("vid", filling, Published).Conflicts).Item);
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public void A_correction_of_a_removed_version_conflicts_and_can_only_be_dropped()
    {
        var correction = Parse(new JsonObject { ["versionId"] = "v1", ["label"] = "Director's cut", ["previous"] = new JsonObject { ["label"] = "Theatrical cut" } });
        var conflict = Assert.Single(VersionCorrections.Merge("vid", correction, null).Conflicts);
        Assert.Equal(("versionCorrections", "v1", MergeConflictKind.RemovedAndChanged), (conflict.Field, conflict.Item, conflict.Kind));
        Assert.Null(conflict.Current);
        var dropped = VersionCorrections.Merge("vid", correction, null, [new MergeResolution("vid", "versionCorrections", "v1", ResolutionChoice.Current)]);
        Assert.Equal((0, null), (dropped.Conflicts.Count, dropped.Correction));
        Assert.Equal("version_removed", Assert.Throws<MergeCorrectionException>(() =>
            VersionCorrections.Merge("vid", correction, null, [new MergeResolution("vid", "versionCorrections", "v1", ResolutionChoice.Draft)])).Code);
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public void Two_tabs_of_one_draft_merge_corrections_by_version()
    {
        static ProposalItem Video(params JsonObject[] corrections) =>
            new("vid", RecordType.Video, ProposalAction.Edit, 1, new JsonObject { ["title"] = "Night train" },
                VersionCorrections: corrections.Length == 0 ? null : new JsonArray([.. corrections]));
        var baseline = Video();
        var local = Video(new JsonObject { ["versionId"] = "v1", ["label"] = "A" });
        var saved = Video(new JsonObject { ["versionId"] = "v2", ["label"] = "B" });
        var outcome = ProposalMerge.Merge([baseline], [local], [saved]);
        Assert.True(outcome.IsClean);
        Assert.Equal(["v1", "v2"], outcome.Items[0].VersionCorrections!.Select(VersionCorrections.VersionIdOf).Order());

        var conflicting = ProposalMerge.Merge([baseline], [local], [Video(new JsonObject { ["versionId"] = "v1", ["label"] = "C" })]);
        Assert.Equal(("versionCorrections", "v1"), (conflicting.Conflicts[0].Field, conflicting.Conflicts[0].Item));
    }
}
