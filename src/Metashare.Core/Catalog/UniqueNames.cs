namespace Metashare.Core.Catalog;

/// <summary>
/// The share's unique name rules: published studios, genres, tags, and sources need a unique primary name within their
/// type, ignoring case. Category names are unique among siblings, including the top level. People and videos may
/// share names. The scope and key feed a partial unique index, which is the last line of defense at publication.
/// </summary>
public static class UniqueNames
{
    /// <summary>The uniqueness scope of a record's primary name, or null when its type allows shared names.</summary>
    public static string? ScopeFor(RecordDocument document) => document.Type switch
    {
        RecordType.Studio => "studio",
        RecordType.Genre => "genre",
        RecordType.Tag => "tag",
        RecordType.Source => "source",
        // Siblings share a scope: the top level, or the children of one parent.
        RecordType.Category => "category:" + ((CategoryDocument)document).ParentId,
        _ => null,
    };

    public static string KeyFor(RecordDocument document) => NameNormalizer.CaseKey(document.Label);
}
