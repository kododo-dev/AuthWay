using Kododo.AuthWay.Data;
using Kododo.AuthWay.Server;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Kododo.AuthWay.SqlServer.Tests;

/// <summary>
/// For <c>dotnet ef migrations add ... --context AuthWayServerDbContext --output-dir Migrations/Server</c> with the
/// storage package as the project and this one as the startup project: here, so that the storage package does not need
/// the engine of the server. The database is not opened.
/// </summary>
internal sealed class ServerDesignTimeFactory : IDesignTimeDbContextFactory<AuthWayServerDbContext>
{
    public AuthWayServerDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AuthWayServerDbContext>().UseSqlServer("Server=localhost;Database=authway", x => x
            .MigrationsAssembly(typeof(AuthWayBuilderExtensions).Assembly.GetName().Name)
            .MigrationsHistoryTable(AuthWayServerDbContext.HistoryTable, AuthWayDbContext<int>.Schema));
        ServerExtensions.Model(options);
        return new AuthWayServerDbContext(options.Options);
    }
}
