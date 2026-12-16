using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Server.Features.Catalog;

namespace Metashare.Server.Tests.Contracts;

/// <summary>
/// The schema check publication runs before it commits (vision 817): complete video documents and collection items are
/// validated against pacanido's pinned contract, embedded in the server from <c>docs/api/vendor/</c>.
/// </summary>
public sealed class PublishedRepresentationSchemaTests
{
    private static readonly PublishedRepresentationSchema Schema = new();

    private static readonly PublishedVersion Version = new("v1version000001", "8e245d9679d31e12", "Broadcast");

    private static JsonObject Video(VideoDocument document, IReadOnlyDictionary<string, RecordDocument>? linked = null) =>
        SourceDocuments.CompleteVideo("video0000000001", document, linked ?? new Dictionary<string, RecordDocument>(), [Version]);

    [Fact]
    public void A_complete_video_with_linked_records_and_its_lookup_match_validate()
    {
        var person = (PersonDocument)RecordDocuments.FromJson(RecordType.Person, new JsonObject { ["name"] = "Ada Example", ["handle"] = "ada" });
        var video = (VideoDocument)RecordDocuments.FromJson(RecordType.Video, new JsonObject
        {
            ["title"] = "Harbor at dawn",
            ["publishedOn"] = "2024-05-01",
            ["credits"] = new JsonArray(new JsonObject { ["personId"] = "person000000001", ["role"] = "performer" }),
        });
        Assert.Null(Schema.CheckVideo(Video(video, new Dictionary<string, RecordDocument> { ["person000000001"] = person }), Version));
        Assert.Null(Schema.CheckNamed(RecordType.Person, SourceDocuments.Named("person000000001", person)));
    }

    [Fact]
    public void A_title_within_the_share_limit_counted_in_text_elements_but_over_the_schema_limit_in_code_points_is_refused()
    {
        // 200 characters as members see them, each an "e" with a combining acute accent: 400 code points.
        var title = string.Concat(Enumerable.Repeat("é", 200));
        Assert.True(Metashare.Core.Accounts.AccountRules.CountCharacters(title) <= CatalogLimits.NameMaxLength);
        var video = (VideoDocument)RecordDocuments.FromJson(RecordType.Video, new JsonObject { ["title"] = title });
        var violation = Schema.CheckVideo(Video(video), Version);
        Assert.NotNull(violation);
        Assert.Equal("/video/title", violation.Pointer);
    }

    [Fact]
    public void A_collection_item_names_the_offending_field()
    {
        var item = new JsonObject { ["id"] = "studio000000001", ["name"] = "Lumen Works", ["externalId1"] = new string('x', 40) };
        var violation = Schema.CheckNamed(RecordType.Studio, item);
        Assert.NotNull(violation);
        Assert.Equal("/externalId1", violation.Pointer);
        Assert.Null(Schema.CheckNamed(RecordType.Studio, new JsonObject { ["id"] = "studio000000001", ["name"] = "Lumen Works", ["ownerPersonId"] = "person000000001" }));
    }

    [Fact]
    public void A_field_the_schema_does_not_define_is_refused()
    {
        var item = new JsonObject { ["id"] = "tag000000000001", ["name"] = "Night", ["logo"] = "abc" };
        Assert.NotNull(Schema.CheckNamed(RecordType.Tag, item));
    }
}
