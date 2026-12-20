using Metashare.Core.Security;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// Chooses the stable ID of a record that a publication creates. The server only ever uses <see cref="RandomRecordIds"/>.
/// The private fixture host (decision record 0006) replaces it so the pacanido conformance fixture can keep its fixed
/// IDs; the release image contains no other implementation and no route or command that loads records.
/// </summary>
public interface IRecordIdSource
{
    /// <summary>A new record ID for the proposal item with the temporary reference <paramref name="reference"/>.</summary>
    string NewRecordId(string reference);

    /// <summary>A new standalone version ID within the given video.</summary>
    string NewVersionId(string videoId) => Secrets.NewId(VersionService.VersionIdLength);
}

/// <summary>Random, unguessable IDs of <see cref="PublicationService.RecordIdLength"/> characters.</summary>
public sealed class RandomRecordIds : IRecordIdSource
{
    public string NewRecordId(string reference) => Secrets.NewId(PublicationService.RecordIdLength);
}
