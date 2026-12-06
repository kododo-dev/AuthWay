using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Kododo.AuthWay.Data;

/// <summary>
/// The tables of the OpenID Connect server, in the <c>authway</c> schema; only with <c>AuthWay.Server</c>, which also
/// adds the tables of its engine to the model. Here, so that the storage packages have the migrations without the
/// engine.
/// </summary>
internal sealed class AuthWayServerDbContext(DbContextOptions<AuthWayServerDbContext> options) : DbContext(options)
{
    public const string HistoryTable = "__ServerMigrationsHistory";

    public DbSet<DbServerKey> Keys => Set<DbServerKey>();

    public DbSet<DbServerApi> Apis => Set<DbServerApi>();

    public DbSet<DbServerSession> Sessions => Set<DbServerSession>();

    public DbSet<DbServerLogout> Logouts => Set<DbServerLogout>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(AuthWayDbContext<int>.Schema);
        var utc = new ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

        modelBuilder.Entity<DbServerKey>(b =>
        {
            b.ToTable("ServerKeys");
            b.HasKey(x => new { x.Use, x.Number });
            b.Property(x => x.Use).IsUnicode(false).HasMaxLength(16);
            b.Property(x => x.Certificate).IsRequired();
            b.Property(x => x.PrivateKey).IsRequired();
            b.Property(x => x.ActivatesAt).HasConversion(utc);
        });

        modelBuilder.Entity<DbServerSession>(b =>
        {
            b.ToTable("ServerSessions");
            b.HasKey(x => new { x.Session, x.App });
            b.Property(x => x.Session).IsUnicode(false).HasMaxLength(64);
            b.Property(x => x.UserId).HasMaxLength(400);
            b.Property(x => x.UsedAt).HasConversion(utc);
            b.HasIndex(x => x.UserId);
            b.HasIndex(x => x.App);
            b.HasIndex(x => x.UsedAt);
        });

        modelBuilder.Entity<DbServerLogout>(b =>
        {
            b.ToTable("ServerLogouts");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Session).IsUnicode(false).HasMaxLength(64);
            b.Property(x => x.UserId).HasMaxLength(400);
            b.Property(x => x.CreatedAt).HasConversion(utc);
            b.Property(x => x.NextAt).HasConversion(utc);
            b.HasIndex(x => x.NextAt);
        });

        modelBuilder.Entity<DbServerApi>(b =>
        {
            b.ToTable("ServerApis");
            b.HasKey(x => x.Name);
            b.Property(x => x.Name).IsUnicode(false).HasMaxLength(100);
            b.Property(x => x.Value).IsRequired();
        });
    }
}

/// <summary>An application the user signed in to in a session, and which wants to know when it ends.</summary>
internal sealed class DbServerSession
{
    public string Session { get; set; } = "";

    public Guid App { get; set; }

    public string UserId { get; set; } = "";

    public DateTime UsedAt { get; set; }
}

/// <summary>A message about the end of a session, until the application takes it.</summary>
internal sealed class DbServerLogout
{
    public Guid Id { get; set; }

    public Guid App { get; set; }

    public string UserId { get; set; } = "";

    public string Session { get; set; } = "";

    public int Tries { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime NextAt { get; set; }
}

/// <summary>An API of the panel, or what the panel changed of one from the code.</summary>
internal sealed class DbServerApi
{
    public string Name { get; set; } = "";

    /// <summary>The settings, as JSON.</summary>
    public string Value { get; set; } = "";
}

/// <summary>A key of the server. Two instances cannot both add the next one: they would have the same number.</summary>
internal sealed class DbServerKey
{
    /// <summary><c>sign</c> or <c>encrypt</c>.</summary>
    public string Use { get; set; } = "";

    public int Number { get; set; }

    public DateTime ActivatesAt { get; set; }

    public byte[] Certificate { get; set; } = [];

    /// <summary>Protected with data protection.</summary>
    public byte[] PrivateKey { get; set; } = [];
}
