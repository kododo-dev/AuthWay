using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Kododo.AuthWay.Data;

/// <summary>
/// AuthWay's own tables, in the <c>authway</c> schema, apart from the application's Identity tables. Generic over the
/// type of the user's key, so that the user id columns have the type of the application's users.
/// </summary>
/// <remarks>
/// The migrations of the storage packages are generic as well and are closed over <typeparamref name="TKey"/> by
/// <see cref="GenericMigrationsAssembly"/>. A change here needs a hand-written migration and a matching change of the
/// model snapshot in every storage package; the tests there fail while they differ.
/// </remarks>
internal sealed class AuthWayDbContext<TKey>(DbContextOptions<AuthWayDbContext<TKey>> options) : DbContext(options)
{
    public const string Schema = "authway";

    public const string HistoryTable = "__EFMigrationsHistory";

    public DbSet<DbGroup> Groups => Set<DbGroup>();

    public DbSet<DbGroupMember<TKey>> GroupMembers => Set<DbGroupMember<TKey>>();

    public DbSet<DbGroupRole<TKey>> GroupRoles => Set<DbGroupRole<TKey>>();

    public DbSet<DbRolePermission<TKey>> RolePermissions => Set<DbRolePermission<TKey>>();

    public DbSet<DbSession<TKey>> Sessions => Set<DbSession<TKey>>();

    public DbSet<DbSecurityEvent> SecurityEvents => Set<DbSecurityEvent>();

    public DbSet<DbSetting> Settings => Set<DbSetting>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<DbGroup>(b =>
        {
            b.ToTable("Groups");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).IsRequired().HasMaxLength(256);
            b.Property(x => x.Description).HasMaxLength(1000);
            b.Property(x => x.Path).IsRequired().IsUnicode(false).HasMaxLength(1700);
            b.HasIndex(x => x.ParentId);
            b.HasIndex(x => x.Path);
            b.HasOne<DbGroup>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DbGroupMember<TKey>>(b =>
        {
            b.ToTable("GroupMembers");
            b.HasKey(x => new { x.GroupId, x.UserId });
            b.HasIndex(x => x.UserId);
            b.HasOne<DbGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DbGroupRole<TKey>>(b =>
        {
            b.ToTable("GroupRoles");
            b.HasKey(x => new { x.GroupId, x.RoleId });
            b.HasIndex(x => x.RoleId);
            b.HasOne<DbGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DbRolePermission<TKey>>(b =>
        {
            b.ToTable("RolePermissions");
            b.HasKey(x => new { x.RoleId, x.Permission });
            b.Property(x => x.Permission).IsUnicode(false).HasMaxLength(128);
        });

        modelBuilder.Entity<DbSetting>(b =>
        {
            b.ToTable("Settings");
            b.HasKey(x => x.Key);
            b.Property(x => x.Key).IsUnicode(false).HasMaxLength(64);
            b.Property(x => x.Value).IsRequired();
        });

        // SQL Server does not keep the kind of a DateTime; every one here is UTC.
        var utc = new ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

        modelBuilder.Entity<DbSession<TKey>>(b =>
        {
            b.ToTable("Sessions");
            b.HasKey(x => x.Id);
            b.Property(x => x.KeyHash).IsRequired().HasMaxLength(32);
            b.Property(x => x.Ticket).IsRequired();
            b.Property(x => x.CreatedAt).HasConversion(utc);
            b.Property(x => x.LastSeenAt).HasConversion(utc);
            b.Property(x => x.ExpiresAt).HasConversion(utc);
            b.Property(x => x.IpAddress).IsUnicode(false).HasMaxLength(64);
            b.Property(x => x.UserAgent).HasMaxLength(512);
            b.HasIndex(x => x.KeyHash).IsUnique();
            b.HasIndex(x => x.UserId);
            b.HasIndex(x => x.ExpiresAt);
        });

        modelBuilder.Entity<DbSecurityEvent>(b =>
        {
            b.ToTable("SecurityEvents");
            b.HasKey(x => x.Id);
            b.Property(x => x.Time).HasConversion(utc);
            b.Property(x => x.Type).IsRequired().IsUnicode(false).HasMaxLength(64);
            b.Property(x => x.UserId).HasMaxLength(450);
            b.Property(x => x.UserName).HasMaxLength(256);
            b.Property(x => x.ActorId).HasMaxLength(450);
            b.Property(x => x.ActorName).HasMaxLength(256);
            b.Property(x => x.IpAddress).IsUnicode(false).HasMaxLength(64);
            b.Property(x => x.UserAgent).HasMaxLength(512);
            b.HasIndex(x => x.Time);
            b.HasIndex(x => new { x.UserId, x.Time });
            b.HasIndex(x => new { x.ActorId, x.Time });
        });
    }
}
