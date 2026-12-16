using System.Net;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Profile pictures are available whenever the storage connection is verified, independent of the artwork policy
/// (vision 896; reconciliation item 15). Setup switches them on when storage verifies there; a connection verified
/// later does the same, unless an Administrator has made their own choice since (decision 0017, proposed decision 1).
/// </summary>
public sealed class ClosureProfilePictureAvailabilityTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M3-20")]
    public async Task A_connection_verified_after_setup_makes_profile_pictures_available_without_artwork()
    {
        var bucket = await storage.CreateBucketAsync();
        await storage.SetPublicReadAsync(bucket, true);
        await using var images = await ImageShare.StartOnBucketAsync(postgres, bucket);
        var share = images.Share;
        // Setup's own check refuses the public bucket, so neither artwork nor pictures are on.
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        Assert.False((await admin.RefreshAsync()).Share.ProfilePicturesAvailable);

        share.Clock.Advance(TimeSpan.FromHours(2));
        await storage.SetPublicReadAsync(bucket, false);
        Assert.True((await admin.VerifyStorageAsync()).Verified);

        var bootstrap = await carla.RefreshAsync();
        Assert.True(bootstrap.Share.ProfilePicturesAvailable);
        // Artwork follows its own policy and stays off until the Administrator switches it on.
        Assert.False(bootstrap.Share.ArtworkEnabled);
        Assert.True((await admin.StorageStatusAsync()).ProfilePicturesEnabled);
        using (var response = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(400, 400)))
        {
            await MemberClient.Expect(response, HttpStatusCode.OK);
        }
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            "SELECT count(*) FROM audit_log WHERE action = 'setting.changed' AND subject_id = 'profiles.pictures_enabled'"));

        // Verifying again changes nothing and records no second change.
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            "SELECT count(*) FROM audit_log WHERE action = 'setting.changed' AND subject_id = 'profiles.pictures_enabled'"));
    }

    [Fact]
    [Trait("Case", "M3-20")]
    public async Task An_administrator_who_switched_pictures_off_keeps_them_off_through_later_verifications()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.RefreshAsync()).Share.ProfilePicturesAvailable);

        share.Clock.Advance(TimeSpan.FromMinutes(5));
        using (var response = await admin.PatchSettingsAsync(new() { ["profiles.pictures_enabled"] = false }))
        {
            await MemberClient.Expect(response, HttpStatusCode.OK);
        }
        share.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        Assert.False((await admin.RefreshAsync()).Share.ProfilePicturesAvailable);
        Assert.False((await admin.StorageStatusAsync()).ProfilePicturesEnabled);

        // The switch still works both ways.
        using (var response = await admin.PatchSettingsAsync(new() { ["profiles.pictures_enabled"] = true }))
        {
            await MemberClient.Expect(response, HttpStatusCode.OK);
        }
        Assert.True((await admin.RefreshAsync()).Share.ProfilePicturesAvailable);
    }
}
