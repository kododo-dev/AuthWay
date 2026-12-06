using System.Text.Json;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Server;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenIddict.Abstractions;
using Testcontainers.MsSql;
using Xunit;

namespace Kododo.AuthWay.SqlServer.Tests;

/// <summary>The tables of the OpenID Connect server.</summary>
public class ServerTests : IAsyncLifetime
{
    private readonly MsSqlContainer _database = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public async ValueTask InitializeAsync() => await _database.StartAsync();

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public void Snapshot_MatchesTheModel()
    {
        using var host = Build("Server=localhost;Database=unused");
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>();

        Assert.False(context.Database.HasPendingModelChanges());
        var script = context.GetService<IMigrator>().GenerateScript();
        Assert.Contains("CREATE TABLE [authway].[ServerKeys]", script);
        Assert.Contains("[authway].[__ServerMigrationsHistory]", script);
    }

    [Fact]
    public async Task Instances_ShareTheKeys_AndTheClientsFollowTheCode()
    {
        using var first = Build(_database.GetConnectionString());
        await first.StartAsync();
        // At the same time, as after a deployment.
        using var second = Build(_database.GetConnectionString(), "shop", "robot");
        using var third = Build(_database.GetConnectionString(), "shop", "robot");
        await Task.WhenAll(second.StartAsync(), third.StartAsync());
        Assert.Equal((2, "robot,shop"), await ReadAsync(third));

        // A client no longer in the code is only marked at first: an instance of the old version may start later.
        using var fourth = Build(_database.GetConnectionString(), "robot");
        await fourth.StartAsync();
        Assert.Equal((2, "robot,shop"), await ReadAsync(fourth));

        // A day later it goes.
        await using (var scope = fourth.Services.CreateAsyncScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var shop = (await manager.FindByClientIdAsync("shop"))!;
            var descriptor = new OpenIddictApplicationDescriptor();
            await manager.PopulateAsync(descriptor, shop);
            Assert.True(descriptor.Properties.ContainsKey(ServerApps.MissingSince));
            descriptor.Properties[ServerApps.MissingSince] =
                JsonSerializer.SerializeToElement(DateTimeOffset.UtcNow - ServerStart.RemovalDelay - TimeSpan.FromMinutes(1));
            await manager.UpdateAsync(shop, descriptor);
        }
        await fourth.Services.GetServices<IHostedService>().OfType<ServerStart>().Single().RemoveOldClientsAsync(default);
        Assert.Equal((2, "robot"), await ReadAsync(fourth));
    }

    [Fact]
    public async Task TwoInstances_StartingWithoutKeys_AgreeOnThem()
    {
        using var setup = Build(_database.GetConnectionString());
        await setup.StartAsync();
        await using (var scope = setup.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Keys.ExecuteDeleteAsync();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => setup.Services.GetRequiredService<ServerKeys>().RefreshAsync(default)));

        Assert.Equal(2, (await ReadAsync(setup)).Keys);
    }

    [Fact]
    public async Task Panel_ReadsAndChangesTheServer()
    {
        using var host = Build(_database.GetConnectionString(), "shop");
        await host.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();

        var (id, secret) = await Read(a => a.CreateAppAsync(new Settings.NewApp("panel", "Panel", "web", "https://panel.example.com/x")));
        Assert.NotNull(secret);
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = id, Subject = "alice", Status = "valid", Type = "permanent", CreationDate = DateTimeOffset.UtcNow,
        });
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        foreach (var subject in new[] { "alice", "bob", "client:panel" })
            await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = id, Subject = subject, Status = "valid", Type = OpenIddictConstants.TokenTypeIdentifiers.RefreshToken,
                CreationDate = DateTimeOffset.UtcNow, ExpirationDate = DateTimeOffset.UtcNow.AddDays(1),
            });

        Assert.Equal([2, 0], (await Read(a => a.GetAppsAsync())).Select(a => a.People));
        Assert.Equal(2, (await Read(a => a.GetAppAsync(id))).App.People);
        Assert.Equal(["alice", "bob"], (await Read(a => a.GetAppUsersAsync(id, 1, 25))).Items.Select(u => u.UserId));
        Assert.Equal((2, 1), ((await Read(a => a.GetAppUsersAsync(id, 2, 1))).Total, (await Read(a => a.GetAppUsersAsync(id, 2, 1))).Items.Count));
        await Do(a => a.RevokeUsersAsync(id));
        Assert.Equal(0, (await Read(a => a.GetAppAsync(id))).App.People);

        await Do(a => a.SaveApiAsync(new Settings.ApiSettings("stock", "Stock", [new Settings.ApiScope("stock", null)], [], "token", null), true));
        Assert.Equal("token", Assert.Single((await Read(a => a.GetApisAsync())).Apis).Mode);
        await Do(a => a.DeleteApiAsync("stock"));
        await Do(a => a.CreateKeyAsync());
        Assert.Equal(2, (await Read(a => a.GetKeysAsync())).Keys.Count);
        await Do(a => a.DeleteAppAsync(id));
        Assert.Single(await Read(a => a.GetAppsAsync()));

        var logout = host.Services.GetRequiredService<ServerLogout>();
        var app = Guid.NewGuid();
        await logout.RememberAsync("one", app, "alice", default);
        await logout.RememberAsync("one", app, "alice", default);
        await logout.RememberAsync("two", app, "alice", default);
        await logout.RememberAsync("three", app, "bob", default);
        Assert.Equal(["one", "three", "two"], await SessionsAsync());
        await logout.EndAllAsync("alice", "two");
        Assert.Equal(["three", "two"], await SessionsAsync());
        await logout.EndAsync(["two"]);
        await logout.EndAppAsync(app, "bob");
        Assert.Empty(await SessionsAsync());
        await logout.SendDueAsync(default);

        async Task<string[]> SessionsAsync()
        {
            await using var request = host.Services.CreateAsyncScope();
            return await request.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Sessions
                .OrderBy(x => x.Session).Select(x => x.Session).ToArrayAsync();
        }

        // A scope for each, as for requests.
        async Task<T> Read<T>(Func<Settings.IServerAdmin, Task<T>> action)
        {
            await using var request = host.Services.CreateAsyncScope();
            return await action(request.ServiceProvider.GetRequiredService<Settings.IServerAdmin>());
        }

        Task Do(Func<Settings.IServerAdmin, Task> action) => Read(async a =>
        {
            await action(a);
            return true;
        });
    }

    private static async Task<(int Keys, string Clients)> ReadAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var clients = new List<string?>();
        await foreach (var client in manager.ListAsync())
            clients.Add(await manager.GetClientIdAsync(client));
        return (await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Keys.CountAsync(), string.Join(",", clients.Order()));
    }

    private static IHost Build(string connectionString, params string[] clients)
    {
        var builder = Host.CreateApplicationBuilder();
        // The same keys for every host here.
        builder.Services.AddDataProtection().SetApplicationName("authway-tests");
        builder.AddAuthWay(x => x.UseSqlServer(connectionString).AddServer(s =>
        {
            s.Issuer = "https://login.example.com";
            foreach (var client in clients)
                s.AddClient(client, c =>
                {
                    c.Secret = "a-secret-of-at-least-32-characters";
                    c.RedirectUris = ["https://shop.example.com/signin"];
                });
        }));
        return builder.Build();
    }
}
