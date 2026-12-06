using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>The group tree through the panel's API.</summary>
public class GroupsTests
{
    [Fact]
    public async Task Move_TakesTheSubtreeAlong()
    {
        await using var app = await TestApp.StartAsync();
        var a = await app.CreateGroupAsync("A");
        var b = await app.CreateGroupAsync("B", a);
        var c = await app.CreateGroupAsync("C", b);
        var d = await app.CreateGroupAsync("D");

        await app.DoAsync("MoveGroup", new { id = b, parentId = d });

        // C went along: D is now above it, so D cannot move under C, and A can.
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("MoveGroup", new { id = d, parentId = c })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("MoveGroup", new { id = d, parentId = d })).StatusCode);
        await app.DoAsync("MoveGroup", new { id = a, parentId = c });
        Assert.Equal(["A<C", "B<D", "C<B", "D<"], await TreeAsync(app));
    }

    [Fact]
    public async Task ACookieWithoutTheNoteOfStoreRoles_LosesOnlyRolesDeletedOrRenamed()
    {
        // As a cookie made before AuthWay noted the roles of the role store in it.
        await using var app = await TestApp.StartAsync(endpoints: a => a.MapGet(
            "/roles", (HttpContext context) =>
                string.Join(",", new[] { "Admin", "Editor", "Robot" }.Where(context.User.IsInRole))));
        var alice = await app.CreateUserAsync("alice");
        await app.CreateRoleAsync("Admin");
        var editor = await app.CreateRoleAsync("Editor");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin", "Editor" } });
        Assert.Equal("Admin,Editor,Robot", await RolesAsync(app, alice, "Admin,Editor,Robot"));

        // Nothing tells whether Admin came from the role store or from the application.
        await app.DoAsync("SetUserRoles", new { id = alice, roles = Array.Empty<string>() });
        Assert.Equal("Admin,Editor,Robot", await RolesAsync(app, alice, "Admin,Editor,Robot"));

        await app.DoAsync("DeleteRole", new { id = editor });
        Assert.Equal("Admin,Robot", await RolesAsync(app, alice, "Admin,Editor,Robot"));
    }

    [Fact]
    public async Task ATokenOfAnotherScheme_GetsOnlyTheRolesOfGroups_AndKeepsItsOwn()
    {
        await using var app = await TestApp.StartAsync(
            configure: x => x.Options.AuthenticationTypes.Add("Bearer"),
            endpoints: a => a.MapGet(
                "/roles", (HttpContext context) =>
                    string.Join(",", new[] { "Admin", "Editor", "Robot" }.Where(context.User.IsInRole))));
        var alice = await app.CreateUserAsync("alice");
        await app.CreateRoleAsync("Admin");
        await app.CreateRoleAsync("Editor");
        await app.CreateRoleAsync("Robot");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin" } });
        var group = await app.CreateGroupAsync("Office");
        await app.DoAsync("SetGroupRoles", new { id = group, roles = new[] { "Editor" } });
        await app.DoAsync("SetGroupMember", new { id = group, userId = alice, member = true });

        // The token gives fewer roles than the user has: Admin is not added, Robot is not taken away.
        Assert.Equal("Editor,Robot", await RolesAsync(app, alice, "Robot", "Bearer"));
        Assert.Equal("Editor", await RolesAsync(app, alice, "", "Bearer"));
    }

    private static async Task<string> RolesAsync(TestApp app, string user, string roles, string type = "Identity.Application")
    {
        var message = new HttpRequestMessage(HttpMethod.Get, "/roles");
        message.Headers.Add("X-User", user);
        message.Headers.Add("X-Type", type);
        message.Headers.Add("X-Roles", roles);
        return await (await app.Client.SendAsync(message)).Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Depth_IsLimited_AlsoWhenMoving()
    {
        await using var app = await TestApp.StartAsync(configure: x => x.Options.MaxGroupDepth = 2);
        var a = await app.CreateGroupAsync("A");
        var b = await app.CreateGroupAsync("B", a);
        var c = await app.CreateGroupAsync("C");

        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("CreateGroup", new { name = "X", parentId = b })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("MoveGroup", new { id = a, parentId = c })).StatusCode);
        Assert.Equal(["A<", "B<A", "C<"], await TreeAsync(app));
    }

    [Fact]
    public async Task Names_AreUniqueAmongSiblings()
    {
        await using var app = await TestApp.StartAsync();
        var a = await app.CreateGroupAsync("A");
        await app.CreateGroupAsync("Team", a);
        var other = await app.CreateGroupAsync("Team");

        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsync("CreateGroup", new { name = "team" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsync("MoveGroup", new { id = other, parentId = a })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsync("UpdateGroup", new { id = other, name = "a" })).StatusCode);
        await app.DoAsync("UpdateGroup", new { id = other, name = "TEAM", description = " The other team " });
    }

    [Fact]
    public async Task Delete_MovesTheChildrenUp()
    {
        await using var app = await TestApp.StartAsync();
        var a = await app.CreateGroupAsync("A");
        var b = await app.CreateGroupAsync("B", a);
        // A child may take the name of the group that goes away.
        var c = await app.CreateGroupAsync("B", b);
        var d = await app.CreateGroupAsync("D", c);

        await app.DoAsync("DeleteGroup", new { id = b, deleteChildren = false });

        Assert.Equal(["A<", "B<A", "D<B"], await TreeAsync(app));
        // The paths moved too.
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("MoveGroup", new { id = a, parentId = d })).StatusCode);
        await app.DoAsync("DeleteGroup", new { id = a, deleteChildren = false });
        Assert.Equal(["B<", "D<B"], await TreeAsync(app));
    }

    [Fact]
    public async Task Delete_WithChildren_DeletesTheSubtree()
    {
        await using var app = await TestApp.StartAsync();
        var alice = await app.CreateUserAsync("alice");
        var a = await app.CreateGroupAsync("A");
        var b = await app.CreateGroupAsync("B", a);
        await app.CreateGroupAsync("C", b);
        await app.CreateGroupAsync("D");
        await app.DoAsync("SetGroupMember", new { id = b, userId = alice, member = true });

        await app.DoAsync("DeleteGroup", new { id = a, deleteChildren = true });

        Assert.Equal(["D<"], await TreeAsync(app));
        var access = await app.PostAsync<JsonElement>("GetUserAccess", new { id = alice });
        Assert.Empty(access.GetProperty("groups").EnumerateArray());
    }

    [Fact]
    public async Task Members_AreAddedOnce_Listed_AndLeaveWithTheirAccount()
    {
        await using var app = await TestApp.StartAsync();
        var alice = await app.CreateUserAsync("alice", "alice@example.com");
        var bob = await app.CreateUserAsync("bob");
        var group = await app.CreateGroupAsync("A");

        await app.DoAsync("SetGroupMember", new { id = group, userId = alice, member = true });
        await app.DoAsync("SetGroupMember", new { id = group, userId = alice, member = true });
        await app.DoAsync("SetGroupMember", new { id = group, userId = bob, member = true });
        var nobody = await app.PostAsync("SetGroupMember", new { id = group, userId = Guid.NewGuid(), member = true });
        var before = await app.PostAsync<JsonElement>("GetGroupMembers", new { id = group });
        await app.DoAsync("DeleteUser", new { id = alice });
        await app.DoAsync("SetGroupMember", new { id = group, userId = bob, member = false });
        var after = await app.PostAsync<JsonElement>("GetGroupMembers", new { id = group });

        Assert.Equal(HttpStatusCode.NotFound, nobody.StatusCode);
        Assert.Equal(2, before.GetProperty("total").GetInt32());
        Assert.Equal(0, after.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task UnknownRolesAndGroups_AreRejected()
    {
        await using var app = await TestApp.StartAsync();
        var group = await app.CreateGroupAsync("A");

        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsync("SetGroupRoles", new { id = group, roles = new[] { "Nope" } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.PostAsync("DeleteGroup", new { id = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.PostAsync("CreateGroup", new { name = "X", parentId = Guid.NewGuid() })).StatusCode);
    }

    /// <summary>Each group with its parent, e.g. <c>B&lt;A</c>.</summary>
    private static async Task<string[]> TreeAsync(TestApp app)
    {
        var groups = (await app.PostAsync<JsonElement>("GetGroups")).EnumerateArray().ToArray();
        var names = groups.ToDictionary(g => g.GetProperty("id").GetString()!, g => g.GetProperty("name").GetString()!);
        return groups
            .Select(g => $"{g.GetProperty("name").GetString()}<{(g.GetProperty("parentId").GetString() is { } p ? names[p] : "")}")
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
