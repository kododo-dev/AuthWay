using Kododo.AuthWay.Authorization;
using System.Security.Claims;
using Kododo.AuthWay.Events;
using Kododo.AuthWay.Groups;
using Kododo.AuthWay.Identity;
using Kododo.AuthWay.Sessions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.MsSql;
using Xunit;

namespace Kododo.AuthWay.SqlServer.Tests;

/// <summary>
/// AuthWay keeping the users itself: the Identity tables in the authway schema, migrated when the application starts,
/// and the panel's queries on them.
/// </summary>
public class ManagedIdentityTests : IAsyncLifetime
{
    private readonly MsSqlContainer _database = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public async ValueTask InitializeAsync() => await _database.StartAsync();

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public void IdentitySnapshot_MatchesTheModel()
    {
        using var host = Build("Server=localhost;Database=unused;TrustServerCertificate=true");
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AuthWayIdentityDbContext>();

        Assert.False(context.Database.HasPendingModelChanges());
        var script = context.GetService<IMigrator>().GenerateScript();
        Assert.Contains("CREATE TABLE [authway].[Users]", script);
        Assert.Contains("CREATE TABLE [authway].[UserPasskeys]", script);
        Assert.Contains("[authway].[__IdentityMigrationsHistory]", script);
    }

    [Fact]
    public async Task Start_MigratesBothContexts_AndThePanelWorksOnTheUsers()
    {
        using var host = Build(_database.GetConnectionString());
        await host.StartAsync();

        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        Assert.Empty(await services.GetRequiredService<AuthWayIdentityDbContext>().Database.GetPendingMigrationsAsync());
        Assert.Empty(await services.GetRequiredService<Data.AuthWayDbContext<Guid>>().Database.GetPendingMigrationsAsync());

        var users = services.GetRequiredService<UserManager<AuthWayUser>>();
        Assert.True((await users.CreateAsync(new AuthWayUser { UserName = "alice", Email = "Alice@Example.com" }, "Passw0rd!")).Succeeded);
        Assert.True((await users.CreateAsync(new AuthWayUser { UserName = "bob", Email = "bob@example.com" })).Succeeded);

        var directory = services.GetRequiredService<IUserDirectory>();
        var bob = (await directory.FindUsersAsync(new UserQuery("BOB", null, null, 1, 10), default)).Items.Single();
        await directory.LockAsync(bob.Id, null, default);
        await directory.CreateRoleAsync("Admin", default);
        var alice = (await directory.FindUsersAsync(new UserQuery("alice@", null, null, 1, 10), default)).Items.Single();
        await directory.SetRolesAsync(alice.Id, ["Admin"], default);

        var locked = await directory.FindUsersAsync(new UserQuery(null, UserFilters.Locked, null, 1, 10), default);
        var admins = await directory.FindUsersAsync(new UserQuery(null, null, "Admin", 1, 10), default);
        var roles = await directory.GetRolesAsync(default);

        Assert.Equal(["bob"], locked.Items.Select(u => u.UserName));
        Assert.Equal(["alice"], admins.Items.Select(u => u.UserName));
        Assert.Equal(["Admin:1"], roles.Select(r => $"{r.Name}:{r.Users}"));
        Assert.True((await directory.GetUserAsync(alice.Id, default))!.HasPassword);
    }

    [Fact]
    public async Task GroupsAndPermissions_WorkOnTheDatabase()
    {
        using var host = Build(_database.GetConnectionString());
        await host.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var directory = services.GetRequiredService<IUserDirectory>();
        var groups = services.GetRequiredService<IGroupDirectory>();
        var permissions = services.GetRequiredService<IPermissionDirectory>();
        var checker = services.GetRequiredService<IPermissionChecker>();

        var user = await directory.CreateUserAsync(new NewUser("carol", null, false, null), default);
        var role = await directory.CreateRoleAsync("Clerk", default);
        await permissions.SetAsync(role, "ORDERS.edit", true, default);
        await permissions.SetAsync(role, "orders.edit", true, default);
        var finance = await groups.CreateAsync("Finance", null, null, default);
        var gdansk = await groups.CreateAsync("Gdańsk", "Office", finance, default);
        var team = await groups.CreateAsync("Team", null, gdansk, default);
        var sales = await groups.CreateAsync("Sales", null, null, default);
        await groups.SetRolesAsync(finance, ["Clerk"], default);
        await groups.SetMemberAsync(team, user, true, default);
        Assert.True(await checker.HasPermissionAsync(user, "orders.edit"));

        await groups.MoveAsync(gdansk, sales, default);
        Assert.False(await checker.HasPermissionAsync(user, "orders.edit"));

        await groups.MoveAsync(gdansk, finance, default);
        await groups.DeleteAsync(gdansk, deleteChildren: false, default);
        Assert.True(await checker.HasPermissionAsync(user, "orders.edit"));
        Assert.Equal(finance, (await groups.GetAllAsync(default)).Single(g => g.Id == team).ParentId);
        Assert.Equal("carol", (await groups.GetMembersAsync(team, 1, 10, default)).Items.Single().UserName);
        Assert.Equal(["orders.edit"], (await permissions.GetAsync(default)).Roles.Single().Permissions);

        await groups.DeleteAsync(finance, deleteChildren: true, default);
        Assert.False(await checker.HasPermissionAsync(user, "orders.edit"));
        Assert.Equal("Sales", Assert.Single(await groups.GetAllAsync(default)).Name);
    }

    /// <summary>Two administrators moving groups into each other at the same time must not make a cycle.</summary>
    [Fact]
    public async Task ConcurrentMoves_DoNotMakeACycle()
    {
        using var host = Build(_database.GetConnectionString());
        await host.StartAsync();
        Guid a, b;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var groups = scope.ServiceProvider.GetRequiredService<IGroupDirectory>();
            a = await groups.CreateAsync("A", null, null, default);
            b = await groups.CreateAsync("B", null, null, default);
        }

        for (var i = 0; i < 20; i++)
        {
            var moves = await Task.WhenAll(Move(a, b), Move(b, a));
            await using var scope = host.Services.CreateAsyncScope();
            var groups = scope.ServiceProvider.GetRequiredService<IGroupDirectory>();
            Assert.Contains(await groups.GetAllAsync(default), g => g.ParentId is null);
            Assert.True(moves.Count(m => m) <= 1);
            await groups.MoveAsync(a, null, default);
            await groups.MoveAsync(b, null, default);
        }

        async Task<bool> Move(Guid group, Guid parent)
        {
            await using var scope = host.Services.CreateAsyncScope();
            try
            {
                await scope.ServiceProvider.GetRequiredService<IGroupDirectory>().MoveAsync(group, parent, default);
                return true;
            }
            catch (DirectoryException e) when (e.Error == DirectoryError.Conflict)
            {
                return false;
            }
        }
    }

    [Fact]
    public async Task SessionsAndEvents_WorkOnTheDatabase()
    {
        using var host = Build(_database.GetConnectionString());
        await host.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var directory = services.GetRequiredService<IUserDirectory>();
        var sessions = services.GetRequiredService<IUserSessions>();
        var store = services.GetRequiredService<SessionStore<Guid>>();
        var user = await directory.CreateUserAsync(new NewUser("dave", null, false, null), default);

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], "Identity.Application");
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Identity.Application");
        var key = await store.StoreAsync(ticket);
        var other = await store.StoreAsync(ticket);
        await store.RenewAsync(key, ticket);
        Assert.Equal(user, (await store.RetrieveAsync(key))!.Principal.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var listed = await sessions.GetAsync(user);
        Assert.Equal(2, listed.Count);
        Assert.All(listed, s => Assert.Equal(DateTimeKind.Utc, s.LastSeenAt.Kind));
        Assert.InRange(listed[0].CreatedAt, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(1));

        Assert.Equal(2, await sessions.RevokeAllAsync(user));
        Assert.Null(await store.RetrieveAsync(key));
        // Renewing does not bring a revoked session back.
        await store.RenewAsync(other, ticket);
        Assert.Null(await store.RetrieveAsync(other));

        var events = services.GetRequiredService<IEventDirectory>();
        await services.GetRequiredService<ISecurityEvents>().RecordAsync(new SecurityEvent("app.custom", user));
        var found = await events.FindAsync(
            new EventQuery(user, null, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), 1, 10), default);
        Assert.Equal(["app.custom", "user.created"], found.Items.Select(e => e.Type));
        Assert.Equal(1, (await events.FindAsync(new EventQuery(user, "user", null, null, 1, 10), default)).Total);
        await new Maintenance<Guid>(
            services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<AuthWayOptions>(),
            NullLogger<Maintenance<Guid>>.Instance).CleanAsync(default);
        Assert.Equal(2, (await events.FindAsync(new EventQuery(user, null, null, null, 1, 10), default)).Total);
    }

    private static IHost Build(string connectionString)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddAuthWay(x => x.UseSqlServer(connectionString)
            .AddSessions()
            .AddPermissions(new PermissionDefinition("orders.edit", "Orders")));
        return builder.Build();
    }
}
