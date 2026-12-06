using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.SqlServer;

/// <summary>
/// For <c>dotnet ef migrations add ... --context AuthWayIdentityDbContext</c> in this project; the database is not
/// opened. Identity reads the schema version from the application's services, so they are given here as at run time.
/// AuthWay's own context has hand-written generic migrations instead.
/// </summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AuthWayIdentityDbContext>
{
    public AuthWayIdentityDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AuthWayIdentityDbContext>()
            .UseApplicationServiceProvider(new ServiceCollection()
                .Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
                .BuildServiceProvider())
            .UseSqlServer("Server=localhost;Database=authway;TrustServerCertificate=true", x => x
                .MigrationsAssembly(typeof(DesignTimeFactory).Assembly.GetName().Name)
                .MigrationsHistoryTable(AuthWayIdentityDbContext.HistoryTable, AuthWayDbContext<int>.Schema))
            .Options);
}
