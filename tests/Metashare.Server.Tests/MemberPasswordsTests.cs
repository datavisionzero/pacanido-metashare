using System.Buffers.Binary;
using Metashare.Server.Features.Members;

namespace Metashare.Server.Tests;

public sealed class MemberPasswordsTests
{
    private static readonly MemberPasswords Passwords = new();

    [Fact]
    public void Hashes_use_pbkdf2_sha512_with_at_least_210000_iterations_and_a_salt()
    {
        var hash = Convert.FromBase64String(Passwords.Hash("a long and unusual passphrase"));
        // Identity V3 layout: format marker, PRF, iteration count, salt length, salt, subkey (big-endian integers).
        Assert.Equal(0x01, hash[0]);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(1)));
        Assert.True(BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(5)) >= 210_000);
        Assert.True(BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(9)) >= 16);
        Assert.NotEqual(Passwords.Hash("same input"), Passwords.Hash("same input"));
    }

    [Fact]
    public void Verifies_only_the_right_password()
    {
        var hash = Passwords.Hash("a long and unusual passphrase");
        Assert.Equal(PasswordCheck.Valid, Passwords.Verify(hash, "a long and unusual passphrase"));
        Assert.Equal(PasswordCheck.Failed, Passwords.Verify(hash, "a long and unusual passphrasE"));
        Assert.Equal(PasswordCheck.Failed, Passwords.Verify(null, "anything at all here"));
    }
}
