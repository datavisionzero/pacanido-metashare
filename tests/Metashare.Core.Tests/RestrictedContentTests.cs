using System.Text.Json.Nodes;
using Metashare.Core.Catalog;

namespace Metashare.Core.Tests;

/// <summary>The pure rules for hidden catalog content (case M3-15, decision record 0021).</summary>
public sealed class RestrictedContentTests
{
    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    private static FieldSpec Spec(RecordType type, string name) => RecordFields.Find(type, name)!;

    private static RecordRestrictions Hide(RecordType type, string field, JsonObject document) =>
        new(type, [new FieldRestriction(field, RestrictedContent.DigestsOf(Spec(type, field), document[field]))]);

    private static readonly Func<string, bool> NoneWithheld = _ => false;

    [Fact]
    public void Digests_ignore_member_order_and_differ_by_value()
    {
        Assert.Equal(RestrictedContent.Digest(JsonNode.Parse("""{"personId":"p1","role":"Actor"}""")),
            RestrictedContent.Digest(JsonNode.Parse("""{"role":"Actor","personId":"p1"}""")));
        Assert.NotEqual(RestrictedContent.Digest(JsonValue.Create("Ada")), RestrictedContent.Digest(JsonValue.Create("ada")));
        Assert.Empty(RestrictedContent.DigestsOf(Spec(RecordType.Person, "birthDate"), JsonValue.Create("")));
        Assert.Equal(2, RestrictedContent.DigestsOf(Spec(RecordType.Person, "alternativeNames"), JsonNode.Parse("""["A","B"]""")).Count);
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public void The_filter_removes_hidden_values_and_items_and_links_to_withheld_records()
    {
        var person = Doc("""{"name":"Ada Vale","birthDate":"1990-01-02","alternativeNames":["A. Vale","Private Name"]}""");
        var restrictions = new RecordRestrictions(RecordType.Person,
        [
            new FieldRestriction("birthDate", RestrictedContent.DigestsOf(Spec(RecordType.Person, "birthDate"), person["birthDate"])),
            new FieldRestriction("alternativeNames", [RestrictedContent.Digest(JsonValue.Create("Private Name"))]),
        ]);
        var filtered = RestrictedContent.Filter(RecordType.Person, person, restrictions, NoneWithheld);
        Assert.Null(filtered["birthDate"]);
        Assert.Equal("""["A. Vale"]""", filtered["alternativeNames"]!.ToJsonString());
        Assert.Equal("Ada Vale", filtered["name"]!.GetValue<string>());
        Assert.False(RestrictedContent.HidesLabel(RecordType.Person, person, restrictions));
        // The original document is unchanged.
        Assert.Equal("1990-01-02", person["birthDate"]!.GetValue<string>());

        var video = Doc("""{"title":"Harbor","studioIds":["s1","s2"],"credits":[{"personId":"p1","role":"Actor"},{"personId":"p2","role":"Director"}]}""");
        var linked = RestrictedContent.Filter(RecordType.Video, video, null, id => id is "s2" or "p1");
        Assert.Equal("""["s1"]""", linked["studioIds"]!.ToJsonString());
        Assert.Equal("""[{"personId":"p2","role":"Director"}]""", linked["credits"]!.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public void A_hidden_title_withholds_the_record_and_stays_hidden_as_an_alternative()
    {
        var video = Doc("""{"title":"Secret Title"}""");
        var restrictions = Hide(RecordType.Video, "title", video);
        Assert.True(RestrictedContent.HidesLabel(RecordType.Video, video, restrictions));

        var renamed = Doc("""{"title":"Public Title","alternativeTitles":["Secret Title","Other"]}""");
        Assert.False(RestrictedContent.HidesLabel(RecordType.Video, renamed, restrictions));
        Assert.Equal("""["Other"]""", RestrictedContent.Filter(RecordType.Video, renamed, restrictions, NoneWithheld)["alternativeTitles"]!.ToJsonString());
        Assert.Equal(["Secret Title"], RestrictedContent.HiddenNames(RecordType.Video, renamed, restrictions));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public void An_edit_of_the_filtered_document_keeps_hidden_content_in_place()
    {
        var current = Doc("""{"name":"Ada Vale","birthDate":"1990-01-02","alternativeNames":["A. Vale","Private Name","Ada V."],"description":"Old"}""");
        var restrictions = new RecordRestrictions(RecordType.Person,
        [
            new FieldRestriction("birthDate", RestrictedContent.DigestsOf(Spec(RecordType.Person, "birthDate"), current["birthDate"])),
            new FieldRestriction("alternativeNames", [RestrictedContent.Digest(JsonValue.Create("Private Name"))]),
        ]);
        var edited = RestrictedContent.Filter(RecordType.Person, current, restrictions, NoneWithheld).DeepClone().AsObject();
        edited["description"] = "New";
        var preserved = RestrictedContent.Preserve(RecordType.Person, edited, current, restrictions);
        Assert.Equal("1990-01-02", preserved["birthDate"]!.GetValue<string>());
        Assert.Equal("""["A. Vale","Private Name","Ada V."]""", preserved["alternativeNames"]!.ToJsonString());
        Assert.Empty(RestrictedContent.Reintroduced(RecordType.Person, preserved, current, restrictions));

        // A new value replaces a hidden single value.
        edited["birthDate"] = "1991-03-04";
        Assert.Equal("1991-03-04", RestrictedContent.Preserve(RecordType.Person, edited, current, restrictions)["birthDate"]!.GetValue<string>());

        // Links to withheld records that the author could not see stay too.
        var video = Doc("""{"title":"Harbor","studioIds":["s1","s2"]}""");
        var proposal = Doc("""{"title":"Harbor 2","studioIds":["s1"]}""");
        Assert.Equal("""["s1","s2"]""", RestrictedContent.Preserve(RecordType.Video, proposal, video, null, id => id == "s2")["studioIds"]!.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public void Hidden_content_cannot_come_back_once_replaced()
    {
        var original = Doc("""{"name":"Ada Vale","birthDate":"1990-01-02"}""");
        var restrictions = Hide(RecordType.Person, "birthDate", original);
        var corrected = Doc("""{"name":"Ada Vale","birthDate":"1991-03-04"}""");
        Assert.Equal(["birthDate"], RestrictedContent.Reintroduced(RecordType.Person, original, corrected, restrictions));
        Assert.Empty(RestrictedContent.Reintroduced(RecordType.Person, corrected, corrected, restrictions));
        Assert.Equal(["birthDate"], RestrictedContent.HiddenFields(RecordType.Person, original, restrictions));
        Assert.Empty(RestrictedContent.HiddenFields(RecordType.Person, corrected, restrictions));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public void Comparisons_and_conflicts_never_show_hidden_content()
    {
        var before = Doc("""{"name":"Ada Vale","birthDate":"1990-01-02","alternativeNames":["A. Vale","Private Name"]}""");
        var after = Doc("""{"name":"Ada Vale","birthDate":"1991-03-04","alternativeNames":["A. Vale"]}""");
        var restrictions = new RecordRestrictions(RecordType.Person,
        [
            new FieldRestriction("birthDate", RestrictedContent.DigestsOf(Spec(RecordType.Person, "birthDate"), before["birthDate"])),
            new FieldRestriction("alternativeNames", [RestrictedContent.Digest(JsonValue.Create("Private Name"))]),
        ]);
        var changes = RecordComparison.Compare(RecordDocuments.Deserialize(RecordType.Person, before.ToJsonString()), RecordDocuments.Deserialize(RecordType.Person, after.ToJsonString()));
        var redacted = RestrictedContent.Redact(RecordType.Person, changes, restrictions);
        var text = string.Join("|", redacted.Select(c => $"{c.Field}:{c.Before?.ToJsonString()}:{c.After?.ToJsonString()}:{string.Join(",", c.Items?.Select(i => i.Before?.ToJsonString()) ?? [])}"));
        Assert.DoesNotContain("1990-01-02", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Private Name", text, StringComparison.Ordinal);
        Assert.Contains("1991-03-04", text, StringComparison.Ordinal);
        Assert.DoesNotContain(redacted, c => c.Field == "alternativeNames");

        var conflict = new MergeConflict("p1", "birthDate", null, MergeConflictKind.BothChanged, JsonValue.Create("1980-01-01"), JsonValue.Create("1985-01-01"), JsonValue.Create("1990-01-02"));
        var safe = RestrictedContent.Redact(RecordType.Person, conflict, restrictions);
        Assert.Null(safe.Current);
        Assert.Equal("1985-01-01", safe.Draft!.GetValue<string>());
    }

    [Fact]
    public void Artwork_is_moderated_per_image_use_and_not_as_a_field()
    {
        Assert.False(RestrictedContent.IsRestrictable(Spec(RecordType.Video, "coverImageId")));
        Assert.True(RestrictedContent.IsRestrictable(Spec(RecordType.Video, "credits")));
    }

    [Fact]
    public void Comparisons_drop_links_to_withheld_records_and_hidden_image_uses()
    {
        const string Cover = "aaaaaaaaaaaaaaaaaaaaaa";
        const string Still = "bbbbbbbbbbbbbbbbbbbbbb";
        var before = Doc($$"""{"title":"Harbor","studioIds":["s_hidden","s_open"],"imageIds":["{{Cover}}","{{Still}}"],"coverImageId":"{{Cover}}"}""");
        var after = Doc($$"""{"title":"Harbor","studioIds":["s_open"],"imageIds":["{{Still}}"],"coverImageId":"{{Still}}"}""");
        var changes = RecordComparison.Compare(RecordDocuments.Deserialize(RecordType.Video, before.ToJsonString()), RecordDocuments.Deserialize(RecordType.Video, after.ToJsonString()));
        var redacted = RestrictedContent.Redact(RecordType.Video, changes, null, id => id == "s_hidden", id => id == Cover);
        var text = string.Join("|", redacted.Select(c => $"{c.Field}:{c.Before?.ToJsonString()}:{c.After?.ToJsonString()}:{string.Join(",", c.Items?.Select(i => i.Key) ?? [])}"));
        Assert.DoesNotContain("s_hidden", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Cover, text, StringComparison.Ordinal);
        // Removing only hidden content is no visible change; a new cover still shows as one.
        Assert.DoesNotContain(redacted, c => c.Field is "studioIds" or "imageIds");
        Assert.Equal(Still, Assert.Single(redacted, c => c.Field == "coverImageId").After!.GetValue<string>());
        Assert.Same(changes, RestrictedContent.Redact(RecordType.Video, changes, null));
    }
}
