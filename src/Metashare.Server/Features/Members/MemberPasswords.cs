using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Metashare.Server.Features.Members;

/// <summary>
/// Password hashing with the framework's PBKDF2 (HMAC-SHA512, per-password salt) at 210,000 iterations or more.
/// A successful verification with outdated parameters asks the caller to store a fresh hash.
/// </summary>
public sealed class MemberPasswords
{
    public const int Iterations = 210_000;

    private static readonly object User = new();
    private readonly PasswordHasher<object> _hasher = new(Options.Create(new PasswordHasherOptions
    {
        CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
        IterationCount = Iterations,
    }));

    // Verified against unknown usernames so a failed sign-in takes the same time either way.
    private readonly Lazy<string> _dummyHash;

    public MemberPasswords()
    {
        _dummyHash = new Lazy<string>(() => Hash("not a real password, used for timing only"));
    }

    public string Hash(string password) => _hasher.HashPassword(User, password);

    public PasswordCheck Verify(string? hash, string password)
    {
        var result = _hasher.VerifyHashedPassword(User, hash ?? _dummyHash.Value, password);
        if (hash is null)
        {
            return PasswordCheck.Failed;
        }
        return result switch
        {
            PasswordVerificationResult.Success => PasswordCheck.Valid,
            PasswordVerificationResult.SuccessRehashNeeded => PasswordCheck.ValidRehashNeeded,
            _ => PasswordCheck.Failed,
        };
    }
}

public enum PasswordCheck
{
    Failed,
    Valid,
    ValidRehashNeeded,
}
