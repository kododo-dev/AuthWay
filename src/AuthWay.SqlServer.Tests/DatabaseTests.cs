using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;
using Xunit;

namespace Kododo.AuthWay.SqlServer.Tests;

/// <summary>The generic migrations applied to a real SQL Server, one database per kind of key.</summary>
public class DatabaseTests : IAsyncLifetime
{
    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public async ValueTask InitializeAsync() => await _sqlServer.StartAsync();

    public async ValueTask DisposeAsync() => await _sqlServer.DisposeAsync();

    [Fact] public Task StringKeys() => MigrateAndUse("keys_string", "user-1");
    [Fact] public Task GuidKeys() => MigrateAndUse("keys_guid", Guid.NewGuid());
    [Fact] public Task IntKeys() => MigrateAndUse("keys_int", 42);

    [Fact]
    public async Task Migrating_Twice_ChangesNothing()
    {
        var (services, context) = Contexts.Create<Guid>(ConnectionString("twice"));
        await using var _ = services;

        await context.Database.MigrateAsync();
        await context.Database.MigrateAsync();

        Assert.Equal(["20261201120000_Init", "20261202120000_Access", "20261202180000_Sessions", "20261203120000_Settings", "20261203180000_GroupAdmins"], await context.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());

        context.Settings.Add(new DbSetting { Key = "login", Value = "{}" });
        await context.SaveChangesAsync();
        Assert.Equal("{}", (await context.Settings.AsNoTracking().SingleAsync()).Value);
    }

    private async Task MigrateAndUse<TKey>(string database, TKey userId) where TKey : IEquatable<TKey>
    {
        var (services, context) = Contexts.Create<TKey>(ConnectionString(database));
        await using var _ = services;

        await context.Database.MigrateAsync();

        var root = new DbGroup { Id = Guid.NewGuid(), Name = "Finance" };
        root.Path = $"/{root.Id:N}/";
        var child = new DbGroup { Id = Guid.NewGuid(), ParentId = root.Id, Name = "Gdańsk" };
        child.Path = $"{root.Path}{child.Id:N}/";
        context.Groups.AddRange(root, child);
        context.GroupMembers.Add(new DbGroupMember<TKey> { GroupId = child.Id, UserId = userId });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        // The user's groups with their ancestors, by the materialized path.
        var paths = await context.GroupMembers
            .Where(m => m.UserId.Equals(userId))
            .Join(context.Groups, m => m.GroupId, g => g.Id, (m, g) => g.Path)
            .ToListAsync();
        var ancestors = await context.Groups
            .Where(g => paths.Any(p => p.StartsWith(g.Path)))
            .Select(g => g.Name)
            .OrderBy(n => n)
            .ToListAsync();

        Assert.Equal(["Finance", "Gdańsk"], ancestors);
    }

    private string ConnectionString(string database) =>
        new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_sqlServer.GetConnectionString()) { InitialCatalog = database }.ConnectionString;
}
