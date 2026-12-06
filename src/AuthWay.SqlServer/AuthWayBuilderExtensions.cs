using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore;

namespace Kododo.AuthWay.SqlServer;

/// <summary>Extension methods for keeping AuthWay's tables in SQL Server.</summary>
public static class AuthWayBuilderExtensions
{
    /// <summary>
    /// Keeps AuthWay's tables in SQL Server, in the <c>authway</c> schema, with their own migrations history tables there:
    /// AuthWay's own tables, and the Identity tables when AuthWay keeps the users itself. They are created and updated
    /// when the application starts.
    /// </summary>
    /// <param name="builder">The AuthWay builder.</param>
    /// <param name="connectionString">The connection string of the database.</param>
    /// <returns>The same builder instance for method chaining.</returns>
    public static AuthWayBuilder UseSqlServer(this AuthWayBuilder builder, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return builder.UseDatabase((_, options, historyTable) => options.UseSqlServer(connectionString, x => x
            .MigrationsAssembly(typeof(AuthWayBuilderExtensions).Assembly.GetName().Name)
            .MigrationsHistoryTable(historyTable, AuthWayDbContext<int>.Schema)));
    }
}
