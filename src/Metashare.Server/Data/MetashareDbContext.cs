using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Data;

/// <summary>
/// The single EF Core context. Entity mappings live next to their feature as <see cref="IEntityTypeConfiguration{TEntity}"/>
/// classes and are picked up by assembly scan. The schema itself comes from the SQL migrations, never from EF Core.
/// </summary>
public sealed class MetashareDbContext(DbContextOptions<MetashareDbContext> options)
    : DbContext(options), IDataProtectionKeyContext
{
    /// <summary>The ASP.NET Core Data Protection key ring, part of every backup.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DataProtectionKey>(e =>
        {
            e.ToTable("data_protection_keys");
            e.HasKey(k => k.Id);
        });
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(MetashareDbContext).Assembly);
    }
}
