using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Images;

/// <summary>A byte-identical optimized file, stored once in object storage under keys derived from its digest.</summary>
public sealed class ImageFileEntity
{
    public string Sha256 { get; set; } = "";

    public int ByteSize { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>The thumbnail's size, or null when the optimized image is itself thumbnail-sized (profile pictures).</summary>
    public int? ThumbnailSize { get; set; }

    public int? ThumbnailWidth { get; set; }

    public int? ThumbnailHeight { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When cleanup first found no reference. The file is deleted once this is older than the delay.</summary>
    public DateTimeOffset? UnreferencedSince { get; set; }

    /// <summary>A request to delete the file without the delay, set for replaced or removed profile pictures.</summary>
    public DateTimeOffset? PurgeRequestedAt { get; set; }

    public string ObjectKey => ImageKeys.Image(Sha256);

    public string? ThumbnailKey => ThumbnailSize is null ? null : ImageKeys.Thumbnail(Sha256);
}

/// <summary>One authorized use of a file, with its own ID, purpose, and visibility.</summary>
public sealed class ImageUseEntity
{
    public string Id { get; set; } = "";

    public string FileSha256 { get; set; } = "";

    public string Purpose { get; set; } = "";

    public Guid? UploadedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When a reviewer hid this use. A hidden use is delivered only to the reviewers who may inspect it.</summary>
    public DateTimeOffset? HiddenAt { get; set; }

    public Guid? HiddenBy { get; set; }

    public string? HiddenReason { get; set; }

    public bool IsHidden => HiddenAt is not null;
}

public static class ImageHolderKinds
{
    /// <summary>A fresh upload that no draft or submission holds yet. It expires after <see cref="ImageStore.UploadHoldDuration"/>.</summary>
    public const string Upload = "upload";

    public const string Draft = "draft";

    public const string Submission = "submission";

    /// <summary>The current document of a published, archived, or retired record.</summary>
    public const string Record = "record";

    /// <summary>A retained revision of a record.</summary>
    public const string Revision = "revision";

    public const string Profile = "profile";
}

/// <summary>A reference that keeps a use and its file alive. See the migration for the holders the triggers maintain.</summary>
public sealed class ImageReferenceEntity
{
    public long Id { get; set; }

    public string UseId { get; set; } = "";

    public string HolderKind { get; set; } = "";

    public Guid? DraftId { get; set; }

    public Guid? SubmissionId { get; set; }

    public int? SubmissionRevision { get; set; }

    public string? RecordId { get; set; }

    public int? RecordRevision { get; set; }

    public Guid? MemberId { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }
}

/// <summary>The verified storage connection: a digest of the configuration, never a credential.</summary>
public sealed class ObjectStorageStateEntity
{
    public short Id { get; set; } = 1;

    public string Fingerprint { get; set; } = "";

    public DateTimeOffset VerifiedAt { get; set; }

    public Guid? VerifiedBy { get; set; }
}

/// <summary>A stored object the database does not know, first seen at a time, removed after the deletion delay.</summary>
public sealed class ImageStorageOrphanEntity
{
    public string ObjectKey { get; set; } = "";

    public DateTimeOffset FirstSeenAt { get; set; }
}

/// <summary>The share's public logo, stored in the database.</summary>
public sealed class ShareLogoEntity
{
    public short Id { get; set; } = 1;

    public byte[] Content { get; set; } = [];

    public string Sha256 { get; set; } = "";

    public int Width { get; set; }

    public int Height { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }
}

/// <summary>Object keys below the configured prefix. Content addressing makes a byte-identical file share its keys.</summary>
public static class ImageKeys
{
    public const string ImagesPrefix = "images/";

    public const string ThumbnailsPrefix = "thumbnails/";

    public const string VerificationPrefix = "metashare-verification/";

    public static string Image(string sha256) => $"{ImagesPrefix}{sha256[..2]}/{sha256}.webp";

    public static string Thumbnail(string sha256) => $"{ThumbnailsPrefix}{sha256[..2]}/{sha256}.webp";

    /// <summary>The advisory lock namespace of stored files (the first key of the two-key form).</summary>
    private const int FileLockNamespace = 1701;

    /// <summary>
    /// Takes the transaction advisory lock of a file digest. The upload that writes a file and the sweep that deletes
    /// unknown objects take it, so the sweep cannot delete an object whose file row an upload has not committed yet.
    /// Requires the caller's transaction.
    /// </summary>
    internal static Task LockFileAsync(Data.MetashareDbContext db, string sha256, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({FileLockNamespace}, hashtext({sha256}))", cancellationToken);

    /// <summary>The digest of a key under <see cref="ImagesPrefix"/> or <see cref="ThumbnailsPrefix"/>, or null for any other key.</summary>
    public static string? DigestOf(string key)
    {
        foreach (var prefix in new[] { ImagesPrefix, ThumbnailsPrefix })
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal) && key.EndsWith(".webp", StringComparison.Ordinal))
            {
                var name = key[(key.LastIndexOf('/') + 1)..^5];
                if (name.Length == 64 && name.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f') && key == (prefix == ImagesPrefix ? Image(name) : Thumbnail(name)))
                {
                    return name;
                }
            }
        }
        return null;
    }
}

internal sealed class ImageEntityConfiguration :
    IEntityTypeConfiguration<ImageFileEntity>,
    IEntityTypeConfiguration<ImageUseEntity>,
    IEntityTypeConfiguration<ImageReferenceEntity>,
    IEntityTypeConfiguration<ObjectStorageStateEntity>,
    IEntityTypeConfiguration<ImageStorageOrphanEntity>,
    IEntityTypeConfiguration<ShareLogoEntity>
{
    public void Configure(EntityTypeBuilder<ImageFileEntity> builder)
    {
        builder.ToTable("image_files");
        builder.HasKey(f => f.Sha256);
        builder.Property(f => f.Sha256).HasColumnName("sha256");
        builder.Ignore(f => f.ObjectKey);
        builder.Ignore(f => f.ThumbnailKey);
    }

    public void Configure(EntityTypeBuilder<ImageUseEntity> builder)
    {
        builder.ToTable("image_uses");
        builder.HasKey(u => u.Id);
        builder.Property(u => u.FileSha256).HasColumnName("file_sha256");
        builder.Ignore(u => u.IsHidden);
    }

    public void Configure(EntityTypeBuilder<ImageReferenceEntity> builder)
    {
        builder.ToTable("image_references");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedOnAdd();
    }

    public void Configure(EntityTypeBuilder<ObjectStorageStateEntity> builder)
    {
        builder.ToTable("object_storage_state");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
    }

    public void Configure(EntityTypeBuilder<ImageStorageOrphanEntity> builder)
    {
        builder.ToTable("image_storage_orphans");
        builder.HasKey(o => o.ObjectKey);
    }

    public void Configure(EntityTypeBuilder<ShareLogoEntity> builder)
    {
        builder.ToTable("share_logo");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Sha256).HasColumnName("sha256");
    }
}
