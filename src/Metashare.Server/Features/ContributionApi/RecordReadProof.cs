using System.Security.Cryptography;
using System.Text;
using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Metashare.Server.Features.ContributionApi;

/// <summary>Authenticates a batch snapshot independently of its reproducible comparison digest.</summary>
internal sealed class RecordReadProof(IDataProtector protector)
{
    public static async Task<RecordReadProof?> ForAsync(MetashareDbContext db, IDataProtectionProvider provider, Actor actor, CancellationToken ct)
    {
        if (!actor.EffectiveScopes.HasFlag(ApiKeyScope.Read) || actor.ApiKeyId is not { } key)
        {
            return null;
        }
        var share = (await db.QueryAsync("SELECT share_id FROM setup_state WHERE id = 1", r => r.GetGuid(0), ct)).Single();
        return new(provider.CreateProtector("Metashare.RecordRead.v1", share.ToString("N"), actor.MemberId.ToString("N"), key));
    }

    private static byte[] Payload(string id, int revision, string token) =>
        Encoding.ASCII.GetBytes(FormattableString.Invariant($"{id}:{revision}:{token}"));

    public string Issue(string id, int revision, string token) =>
        WebEncoders.Base64UrlEncode(protector.Protect(Payload(id, revision, token)));

    public bool Matches(KnownRecord item)
    {
        if (item.ChangeToken is null || item.ReadProof is not { Length: > 0 and <= 512 } proof)
        {
            return false;
        }
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(proof);
            // Reject noncanonical encodings, including mutations of the unused bits in the last character.
            return WebEncoders.Base64UrlEncode(bytes) == proof &&
                CryptographicOperations.FixedTimeEquals(protector.Unprotect(bytes), Payload(item.Id, item.Revision, item.ChangeToken));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }
}
