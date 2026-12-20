using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Metashare.Server.Features.Catalog;

namespace Metashare.TestHost;

/// <summary>
/// The private fixture loader of the pacanido conformance suite (decision records 0006 and 0023). Records of the Signal
/// fixture need fixed IDs such as <c>signal</c> and <c>relay</c>, which member actions never produce. A test arms a
/// mapping from proposal references to IDs; the next publication that creates an item with such a reference takes the
/// fixed ID once. Everything else, including validation, sorting keys, and indexes, runs through the normal publication
/// path, and unarmed references get random IDs as in production. Only the fixture host contains this class.
/// </summary>
public sealed partial class FixtureRecordIds : IRecordIdSource
{
    /// <summary>References that may take a fixed ID start with this prefix, so ordinary references never do.</summary>
    public const string ReferencePrefix = "fixture:";

    private readonly ConcurrentDictionary<string, string> _armed = new(StringComparer.Ordinal);
    private readonly IRecordIdSource _random = new RandomRecordIds();

    private readonly ConcurrentDictionary<string, string> _versions = new(StringComparer.Ordinal);

    public void ArmVersion(string videoId, string versionId)
    {
        if (!IdPattern().IsMatch(videoId) || !IdPattern().IsMatch(versionId))
        {
            throw new ArgumentException("Invalid fixture video or version ID.");
        }
        _versions[videoId] = versionId;
    }

    public string NewVersionId(string videoId) =>
        _versions.TryRemove(videoId, out var id) ? id : _random.NewVersionId(videoId);

    /// <summary>Arms fixed IDs by reference. Returns an English error, or null when every pair is acceptable.</summary>
    public string? Arm(IReadOnlyDictionary<string, string> ids)
    {
        foreach (var (reference, id) in ids)
        {
            if (!reference.StartsWith(ReferencePrefix, StringComparison.Ordinal) || !IdPattern().IsMatch(id))
            {
                return $"Use references that start with {ReferencePrefix} and IDs of 1 to 200 letters, digits, '-', or '_'.";
            }
        }
        foreach (var (reference, id) in ids)
        {
            _armed[reference] = id;
        }
        return null;
    }

    public string NewRecordId(string reference) =>
        _armed.TryRemove(reference, out var id) ? id : _random.NewRecordId(reference);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
