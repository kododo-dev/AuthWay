using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Kododo.AuthWay.PostgreSQL.Migrations;

/// <summary>
/// The model after the last migration, written by hand and generic over the type of the user's key like the
/// migrations. EF Core compares it with <see cref="AuthWayDbContext{TKey}"/> and refuses to migrate while they differ,
/// so a change of the model needs a migration and a change here.
/// </summary>
[DbContext(typeof(AuthWayDbContext<>))]
internal sealed class AuthWayModelSnapshot<TKey> : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(AuthWayDbContext<int>.Schema);

        modelBuilder.Entity("Kododo.AuthWay.Data.DbGroup", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<Guid?>("ParentId").HasColumnType("uuid");
            b.Property<string>("Name").IsRequired().HasMaxLength(256).HasColumnType("character varying(256)");
            b.Property<string>("Description").HasMaxLength(1000).HasColumnType("character varying(1000)");
            b.Property<string>("Path").IsRequired().IsUnicode(false).HasMaxLength(1700).HasColumnType("character varying(1700)");
            b.HasKey("Id");
            b.HasIndex("ParentId");
            b.HasIndex("Path");
            b.ToTable("Groups", AuthWayDbContext<int>.Schema);
        });

        modelBuilder.Entity("Kododo.AuthWay.Data.DbGroupMember", b =>
        {
            b.Property<Guid>("GroupId").HasColumnType("uuid");
            // No column type: it follows the key, as in the migration.
            b.Property<TKey>("UserId");
            b.Property<bool>("IsAdmin").HasColumnType("boolean");
            b.HasKey("GroupId", "UserId");
            b.HasIndex("UserId");
            b.ToTable("GroupMembers", AuthWayDbContext<int>.Schema);
        });

        modelBuilder.Entity("Kododo.AuthWay.Data.DbGroupRole", b =>
        {
            b.Property<Guid>("GroupId").HasColumnType("uuid");
            b.Property<TKey>("RoleId");
            b.HasKey("GroupId", "RoleId");
            b.HasIndex("RoleId");
            b.ToTable("GroupRoles", AuthWayDbContext<int>.Schema);
        });

        modelBuilder.Entity("Kododo.AuthWay.Data.DbRolePermission", b =>
        {
            b.Property<TKey>("RoleId");
            b.Property<string>("Permission").IsUnicode(false).HasMaxLength(128).HasColumnType("character varying(128)");
            b.HasKey("RoleId", "Permission");
            b.ToTable("RolePermissions", AuthWayDbContext<int>.Schema);
        });

        modelBuilder.Entity("Kododo.AuthWay.Data.DbSession", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<TKey>("UserId");
            b.Property<byte[]>("KeyHash").IsRequired().HasMaxLength(32).HasColumnType("bytea");
            b.Property<byte[]>("Ticket").IsRequired().HasColumnType("bytea");
            b.Property<DateTime>("CreatedAt").HasColumnType("timestamp with time zone");
            b.Property<DateTime>("LastSeenAt").HasColumnType("timestamp with time zone");
            b.Property<DateTime>("ExpiresAt").HasColumnType("timestamp with time zone");
            b.Property<string>("IpAddress").IsUnicode(false).HasMaxLength(64).HasColumnType("character varying(64)");
            b.Property<string>("UserAgent").HasMaxLength(512).HasColumnType("character varying(512)");
            b.HasKey("Id");
            b.HasIndex("KeyHash").IsUnique();
            b.HasIndex("UserId");
            b.HasIndex("ExpiresAt");
            b.ToTable("Sessions", AuthWayDbContext<int>.Schema);
        });

        modelBuilder.Entity("Kododo.AuthWay.Data.DbSetting", b =>
        {
            b.Property<string>("Key").IsUnicode(false).HasMaxLength(64).HasColumnType("character varying(64)");
            b.Property<string>("Value").IsRequired().HasColumnType("text");
            b.HasKey("Key");
            b.ToTable("Settings", AuthWayDbContext<int>.Schema);
        });

        modelBuilder.Entity("Kododo.AuthWay.Data.DbSecurityEvent", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<DateTime>("Time").HasColumnType("timestamp with time zone");
            b.Property<string>("Type").IsRequired().IsUnicode(false).HasMaxLength(64).HasColumnType("character varying(64)");
            b.Property<string>("UserId").HasMaxLength(450).HasColumnType("character varying(450)");
            b.Property<string>("UserName").HasMaxLength(256).HasColumnType("character varying(256)");
            b.Property<string>("ActorId").HasMaxLength(450).HasColumnType("character varying(450)");
            b.Property<string>("ActorName").HasMaxLength(256).HasColumnType("character varying(256)");
            b.Property<string>("IpAddress").IsUnicode(false).HasMaxLength(64).HasColumnType("character varying(64)");
            b.Property<string>("UserAgent").HasMaxLength(512).HasColumnType("character varying(512)");
            b.Property<string>("Details").HasColumnType("text");
            b.HasKey("Id");
            b.HasIndex("Time");
            b.HasIndex("UserId", "Time");
            b.HasIndex("ActorId", "Time");
            b.ToTable("SecurityEvents", AuthWayDbContext<int>.Schema);
        });

        modelBuilder.Entity("Kododo.AuthWay.Data.DbGroup", b =>
        {
            b.HasOne("Kododo.AuthWay.Data.DbGroup", null)
                .WithMany()
                .HasForeignKey("ParentId")
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity("Kododo.AuthWay.Data.DbGroupMember", b =>
        {
            b.HasOne("Kododo.AuthWay.Data.DbGroup", null)
                .WithMany()
                .HasForeignKey("GroupId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });

        modelBuilder.Entity("Kododo.AuthWay.Data.DbGroupRole", b =>
        {
            b.HasOne("Kododo.AuthWay.Data.DbGroup", null)
                .WithMany()
                .HasForeignKey("GroupId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });
    }
}
