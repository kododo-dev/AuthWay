using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Kododo.AuthWay.Identity;
using Kododo.Way.Shell;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>Permissions on endpoints, from the roles of users and of their groups.</summary>
public class PermissionsTests
{
    public static class Permissions
    {
        [PermissionGroup("Customer orders")]
        public static class Orders
        {
            [Permission("See orders", Description = "The list and the details.")]
            public const string View = "orders.view";

            public const string Edit = "orders.edit";
        }
    }

    private static Task<TestApp> StartAsync(
        Action<AuthWayBuilder>? configure = null, Action<IServiceCollection>? services = null) =>
        TestApp.StartAsync(
            configure: x =>
            {
                x.AddPermissions(typeof(Permissions));
                configure?.Invoke(x);
            },
            services: services,
            endpoints: app =>
            {
                app.MapGet("/orders", () => "").RequirePermission(Permissions.Orders.View);
                app.MapGet("/attribute", [Authorize(Policy = "perm:orders.view")] () => "");
                app.MapGet("/both", () => "").RequirePermission("orders.view", "orders.edit");
                app.MapGet("/accounting", [Authorize(Roles = "Accountant")] () => "");
                app.MapGet("/config", () => "").RequirePermission("configway");
                app.MapGet("/mine", async (ClaimsPrincipal user, IPermissionChecker checker) =>
                    string.Join(",", await checker.GetPermissionsAsync(user)));
                app.MapGet("/claims", (ClaimsPrincipal user) => user.FindFirst("app")?.Value);
            });

    [Fact]
    public async Task Endpoints_FollowThePermissionsOfTheUsersRoles_AtOnce()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice");
        var clerk = await app.CreateRoleAsync("Clerk");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Clerk" } });

        Assert.Equal(HttpStatusCode.Unauthorized, await app.GetAsync("/orders", null));
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/orders", alice));

        await app.DoAsync("SetRolePermission", new { roleId = clerk, permission = "Orders.VIEW", granted = true });
        Assert.Equal(HttpStatusCode.OK, await app.GetAsync("/orders", alice));
        Assert.Equal(HttpStatusCode.OK, await app.GetAsync("/attribute", alice));
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/both", alice));
        Assert.Equal("orders.view", await (await app.SendAsync("/mine", alice)).Content.ReadAsStringAsync());

        await app.DoAsync("SetRolePermission", new { roleId = clerk, permission = "orders.view", granted = false });
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/orders", alice));
    }

    [Fact]
    public async Task RolesOfGroups_AreInherited_GivePermissions_AndBecomeRoleClaims()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice");
        var accountant = await app.CreateRoleAsync("Accountant");
        await app.DoAsync("SetRolePermission", new { roleId = accountant, permission = "orders.view", granted = true });
        var finance = await app.CreateGroupAsync("Finance");
        var gdansk = await app.CreateGroupAsync("Gdańsk", finance);
        await app.DoAsync("SetGroupRoles", new { id = finance, roles = new[] { "Accountant" } });
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/accounting", alice));

        await app.DoAsync("SetGroupMember", new { id = gdansk, userId = alice, member = true });
        Assert.Equal(HttpStatusCode.OK, await app.GetAsync("/orders", alice));
        Assert.Equal(HttpStatusCode.OK, await app.GetAsync("/accounting", alice));

        var access = await app.PostAsync<JsonElement>("GetUserAccess", new { id = alice });
        var role = Assert.Single(access.GetProperty("roles").EnumerateArray());
        Assert.Equal("Accountant", role.GetProperty("role").GetString());
        Assert.Equal("Finance > Gdańsk", role.GetProperty("group").GetString());
        Assert.Equal(gdansk, Assert.Single(access.GetProperty("groups").EnumerateArray()).GetString());

        // Outside the group the roles are gone.
        await app.DoAsync("MoveGroup", new { id = gdansk, parentId = (string?)null });
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/orders", alice));
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/accounting", alice));
    }

    [Fact]
    public async Task IdsFromElsewhere_AreNotTheIdsOfUsers()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice");
        var clerk = await app.CreateRoleAsync("Clerk");
        await app.DoAsync("SetRolePermission", new { roleId = clerk, permission = "orders.view", granted = true });
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Clerk" } });

        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/orders", alice, type: "Google"));
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/orders", "not-a-guid"));
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/orders", Guid.NewGuid().ToString()));
    }

    [Fact]
    public async Task ARoleWithAllPermissions_HasThemAll_AndCannotLoseThem()
    {
        await using var app = await StartAsync(x => x.GrantAllPermissionsTo("admin"));
        var alice = await app.CreateUserAsync("alice");
        var admin = await app.CreateRoleAsync("Admin");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin" } });

        var change = await app.PostAsync("SetRolePermission", new { roleId = admin, permission = "orders.view", granted = false });

        Assert.Equal(HttpStatusCode.OK, await app.GetAsync("/both", alice));
        Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
    }

    [Fact]
    public async Task Matrix_HasTheDefinedPermissions_ThenThoseEndpointsRequire()
    {
        await using var app = await StartAsync();
        await app.CreateRoleAsync("Clerk");

        var matrix = await app.PostAsync<JsonElement>("GetPermissions");

        var permissions = matrix.GetProperty("permissions").EnumerateArray().ToArray();
        Assert.Equal(["orders.view", "orders.edit", "configway"], permissions.Select(p => p.GetProperty("name").GetString()!));
        Assert.Equal("Customer orders", permissions[0].GetProperty("group").GetString());
        Assert.Equal("See orders", permissions[0].GetProperty("title").GetString());
        Assert.Equal("Clerk", Assert.Single(matrix.GetProperty("roles").EnumerateArray()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task UnknownPermissionsAndRoles_AreNotFound()
    {
        await using var app = await StartAsync();
        var clerk = await app.CreateRoleAsync("Clerk");

        var permission = await app.PostAsync("SetRolePermission", new { roleId = clerk, permission = "nope", granted = true });
        var role = await app.PostAsync("SetRolePermission", new { roleId = "nope", permission = "orders.view", granted = true });

        Assert.Equal(HttpStatusCode.NotFound, permission.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, role.StatusCode);
    }

    [Fact]
    public async Task DeletedRole_LeavesNothingForARoleWithTheSameName()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice");
        var clerk = await app.CreateRoleAsync("Clerk");
        await app.DoAsync("SetRolePermission", new { roleId = clerk, permission = "orders.view", granted = true });
        var group = await app.CreateGroupAsync("Sales");
        await app.DoAsync("SetGroupRoles", new { id = group, roles = new[] { "Clerk" } });
        await app.DoAsync("SetGroupMember", new { id = group, userId = alice, member = true });
        Assert.Equal(HttpStatusCode.OK, await app.GetAsync("/orders", alice));

        await app.DoAsync("DeleteRole", new { id = clerk });
        await app.CreateRoleAsync("Clerk");

        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/orders", alice));
        Assert.Empty((await app.PostAsync<JsonElement>("GetGroups"))[0].GetProperty("roles").EnumerateArray());
    }

    [Fact]
    public async Task TheApplicationsOwnClaimsTransformation_StillRuns()
    {
        await using var app = await StartAsync(services: s => s.AddScoped<IClaimsTransformation, AppTransformation>());
        var alice = await app.CreateUserAsync("alice");

        Assert.Equal("yes", await (await app.SendAsync("/claims", alice)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ThePanelItself_CanRequireAPermission()
    {
        await using var app = await TestApp.StartAsync(
            decide: g => g.RequirePermission("authway"),
            configure: x => x.GrantAllPermissionsTo("Admin"));

        Assert.Equal(HttpStatusCode.Unauthorized, await app.GetAsync("/auth/", null));
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/auth/", Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.PostAsync("SetRolePermission")).StatusCode);
    }

    [Fact]
    public async Task WayShell_ListsAWay_OnlyForUsersWithItsPermission()
    {
        await using var app = await TestApp.StartAsync(
            decide: g => g.RequirePermission("authway"),
            configure: x => x.GrantAllPermissionsTo("Admin"),
            endpoints: a => a.UseWayShell("/admin").RequireAuthorization());
        string admin, other;
        await using (var scope = app.App.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            admin = await directory.CreateUserAsync(new NewUser("admin", null, false, null), default);
            other = await directory.CreateUserAsync(new NewUser("other", null, false, null), default);
            await directory.CreateRoleAsync("Admin", default);
            await directory.SetRolesAsync(admin, ["Admin"], default);
        }

        var forAdmin = await (await app.SendAsync("/admin/", admin)).Content.ReadAsStringAsync();
        var forOther = await (await app.SendAsync("/admin/", other)).Content.ReadAsStringAsync();

        Assert.Contains("\"apiBase\":\"/auth/api\"", forAdmin);
        Assert.Contains("<title>", forOther);
        Assert.DoesNotContain("\"apiBase\":\"/auth/api\"", forOther);
    }

    [Fact]
    public async Task WithoutADatabase_PermissionsAndGroupsAreNotSupported_AndNobodyHasAny()
    {
        await using var app = await TestApp.StartAsync(
            database: false, endpoints: a => a.MapGet("/orders", () => "").RequirePermission("orders.view"));
        var alice = await app.CreateUserAsync("alice");

        var capabilities = await app.PostAsync<JsonElement>("GetCapabilities");

        Assert.False(capabilities.GetProperty("permissions").GetBoolean());
        Assert.False(capabilities.GetProperty("groups").GetBoolean());
        Assert.Equal(HttpStatusCode.NotImplemented, (await app.PostAsync("GetPermissions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await app.PostAsync("GetGroups")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await app.GetAsync("/orders", alice));
    }

    [Theory]
    [InlineData("")]
    [InlineData("orders edit")]
    [InlineData("zamówienia")]
    public void InvalidNames_AreRejected(string name) =>
        Assert.Throws<ArgumentException>(() => new RequirePermissionAttribute(name));

    [Fact]
    public async Task APermissionDefinedTwice_IsRejected() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StartAsync(x => x.AddPermissions(new PermissionDefinition("Orders.View", "Other"))));

    private sealed class AppTransformation : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            var copy = principal.Clone();
            ((ClaimsIdentity)copy.Identity!).AddClaim(new Claim("app", "yes"));
            return Task.FromResult(copy);
        }
    }
}
