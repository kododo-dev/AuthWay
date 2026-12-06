using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kododo.AuthWay.UI;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>Administrators of groups: what they see and change, and above all what they do not.</summary>
public class GroupAdminTests
{
    [Fact]
    public async Task OnlyTheAdministratorOfAGroup_IsLetIn()
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);

        Assert.Equal(HttpStatusCode.Unauthorized, (await MyAsync(app, "GetMyGroups", null, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MyAsync(app, "GetMyGroups", null, t.Bob)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await MyAsync(app, "GetMyGroups", null, t.Eve)).StatusCode);

        // The same id from somewhere else is someone else.
        Assert.Equal(HttpStatusCode.Forbidden, (await MyAsync(app, "GetMyGroups", null, t.Eve, "Google")).StatusCode);

        await app.DoAsync("SetGroupAdmin", new { id = t.Finance, userId = t.Eve, admin = false });
        Assert.Equal(HttpStatusCode.Forbidden, (await MyAsync(app, "GetMyGroups", null, t.Eve)).StatusCode);
    }

    [Theory]
    [InlineData("GetUsers")]
    [InlineData("GetUser")]
    [InlineData("GetGroups")]
    [InlineData("SetGroupMember")]
    [InlineData("SetGroupAdmin")]
    [InlineData("SetGroupRoles")]
    [InlineData("SetUserRoles")]
    [InlineData("DeleteGroup")]
    public async Task TheRestOfThePanel_IsNotThere(string request)
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);
        // The path belongs to the page, which is only read.
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await MyAsync(app, request, new { id = t.Finance }, t.Eve)).StatusCode);
    }

    [Fact]
    public async Task TheySee_TheirGroupAndThoseBelow()
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);

        var groups = await ReadAsync(app, "GetMyGroups", null, t.Eve);
        Assert.Equal(["Finance", "Finance > Gdansk"], groups.EnumerateArray().Select(g => g.GetProperty("path").GetString()));
        Assert.Equal(JsonValueKind.Null, groups[0].GetProperty("parentId").ValueKind);

        Assert.Equal(["bob/Gdansk/True", "eve/Finance/False"], await MembersAsync(app, t.Eve));
        Assert.Equal(["bob/Gdansk/True"], await MembersAsync(app, t.Eve, search: "BOB@"));
        Assert.Equal(["eve/Finance/False"], await MembersAsync(app, t.Eve, t.Finance));
        Assert.Equal(HttpStatusCode.NotFound, (await MyAsync(app, "GetMyGroupMembers", new { groupId = t.Sales }, t.Eve)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await MyAsync(app, "GetMyGroupMembers", new { groupId = t.Company }, t.Eve)).StatusCode);
    }

    [Fact]
    public async Task TheyChange_TheMembersOfThese()
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);

        await OkAsync(app, "AddMyGroupMember", new { groupId = t.Finance, name = "carol" }, t.Eve);
        await OkAsync(app, "MoveMyGroupMember", new { groupId = t.Finance, toGroupId = t.Gdansk, userId = t.Carol }, t.Eve);
        Assert.Equal(["bob/Gdansk/True", "carol/Gdansk/True", "eve/Finance/False"], await MembersAsync(app, t.Eve));
        await OkAsync(app, "RemoveMyGroupMember", new { groupId = t.Gdansk, userId = t.Bob }, t.Eve);
        Assert.Equal(["carol/Gdansk/True", "eve/Finance/False"], await MembersAsync(app, t.Eve));

        var events = (await app.PostAsync<JsonElement>("GetEvents", new { page = 1, pageSize = 50 })).GetProperty("items").EnumerateArray()
            .Where(e => e.GetProperty("actorId").GetString() == t.Eve).Select(e => e.GetProperty("type").GetString()!).Order().ToArray();
        Assert.Equal(["group.member_added", "group.member_added", "group.member_removed", "group.member_removed"], events);
    }

    [Fact]
    public async Task TheyDoNotChange_OtherGroups()
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);

        foreach (var group in new[] { t.Sales, t.Company })
        {
            await RefusedAsync(app, HttpStatusCode.NotFound, "AddMyGroupMember", new { groupId = group, name = "bob" }, t.Eve);
            await RefusedAsync(app, HttpStatusCode.NotFound, "RemoveMyGroupMember", new { groupId = group, userId = t.Carol }, t.Eve);
            await RefusedAsync(app, HttpStatusCode.NotFound, "MoveMyGroupMember", new { groupId = t.Gdansk, toGroupId = group, userId = t.Bob }, t.Eve);
            await RefusedAsync(app, HttpStatusCode.NotFound, "MoveMyGroupMember", new { groupId = group, toGroupId = t.Gdansk, userId = t.Carol }, t.Eve);
        }
        // Not through a group they manage either: carol is not a member of it.
        await RefusedAsync(app, HttpStatusCode.NotFound, "MoveMyGroupMember", new { groupId = t.Finance, toGroupId = t.Gdansk, userId = t.Carol }, t.Eve);
    }

    [Fact]
    public async Task TheyDoNotChange_ThemselvesOrOtherAdministrators()
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);
        await app.DoAsync("SetGroupAdmin", new { id = t.Gdansk, userId = t.Bob, admin = true });

        await RefusedAsync(app, HttpStatusCode.Conflict, "AddMyGroupMember", new { groupId = t.Gdansk, name = "eve" }, t.Eve);
        await RefusedAsync(app, HttpStatusCode.Conflict, "MoveMyGroupMember", new { groupId = t.Finance, toGroupId = t.Gdansk, userId = t.Eve.ToUpperInvariant() }, t.Eve);
        await RefusedAsync(app, HttpStatusCode.Conflict, "RemoveMyGroupMember", new { groupId = t.Gdansk, userId = t.Bob }, t.Eve);
        Assert.Equal(["bob/Gdansk/False", "eve/Finance/False"], await MembersAsync(app, t.Eve));
        // The one below does not reach up.
        await RefusedAsync(app, HttpStatusCode.NotFound, "RemoveMyGroupMember", new { groupId = t.Finance, userId = t.Eve }, t.Bob);
    }

    [Fact]
    public async Task AGroupThatGivesEveryPermission_IsLocked()
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);
        await app.CreateRoleAsync("Admin");
        await app.DoAsync("SetGroupRoles", new { id = t.Company, roles = new[] { "Admin" } });

        // Also when the role comes from above.
        Assert.All((await ReadAsync(app, "GetMyGroups", null, t.Eve)).EnumerateArray(), g => Assert.True(g.GetProperty("locked").GetBoolean()));
        Assert.Equal(["bob/Gdansk/False", "eve/Finance/False"], await MembersAsync(app, t.Eve));
        await RefusedAsync(app, HttpStatusCode.Conflict, "AddMyGroupMember", new { groupId = t.Gdansk, name = "carol" }, t.Eve);
        await RefusedAsync(app, HttpStatusCode.Conflict, "RemoveMyGroupMember", new { groupId = t.Gdansk, userId = t.Bob }, t.Eve);

        await app.DoAsync("SetGroupRoles", new { id = t.Company, roles = Array.Empty<string>() });
        await app.DoAsync("SetGroupRoles", new { id = t.Gdansk, roles = new[] { "Admin" } });
        await OkAsync(app, "AddMyGroupMember", new { groupId = t.Finance, name = "carol" }, t.Eve);
        await RefusedAsync(app, HttpStatusCode.Conflict, "MoveMyGroupMember", new { groupId = t.Finance, toGroupId = t.Gdansk, userId = t.Carol }, t.Eve);
    }

    [Theory]
    [InlineData("auth.edit")]
    [InlineData("auth.view")]
    [InlineData("users.impersonate")]
    public async Task AGroupWithAPermissionOverUsers_IsLocked(string permission)
    {
        await using var app = await StartAsync(admin: true);
        var t = await SeedAsync(app);
        var role = await app.CreateRoleAsync("Office");
        await app.DoAsync("SetRolePermission", new { roleId = role, permission, granted = true });
        await app.DoAsync("SetGroupRoles", new { id = t.Gdansk, roles = new[] { "Office" } });
        await OkAsync(app, "AddMyGroupMember", new { groupId = t.Finance, name = "carol" }, t.Eve);
        // Only now: the panel has to be open to set the rest up.
        app.App.Services.GetRequiredService<PanelOptions>().EditPermission = "auth.edit";

        var locked = (await ReadAsync(app, "GetMyGroups", null, t.Eve)).EnumerateArray()
            .ToDictionary(g => g.GetProperty("name").GetString()!, g => g.GetProperty("locked").GetBoolean());
        Assert.Equal(new Dictionary<string, bool> { ["Finance"] = false, ["Gdansk"] = true }, locked);
        await RefusedAsync(app, HttpStatusCode.Conflict, "AddMyGroupMember", new { groupId = t.Gdansk, name = "carol" }, t.Eve);
        await RefusedAsync(app, HttpStatusCode.Conflict, "MoveMyGroupMember", new { groupId = t.Finance, toGroupId = t.Gdansk, userId = t.Carol }, t.Eve);
        await RefusedAsync(app, HttpStatusCode.Conflict, "RemoveMyGroupMember", new { groupId = t.Gdansk, userId = t.Bob }, t.Eve);
    }

    [Theory]
    [InlineData("policy")]
    [InlineData("roles")]
    [InlineData("default")]
    [InlineData("claim")]
    public async Task AGroupWithARoleThatOpensThePanel_IsLocked(string how)
    {
        await using var app = await StartAsync(
            services: s => s.AddAuthorization(o =>
            {
                o.AddPolicy("Office", p => p.RequireRole("Office"));
                o.AddPolicy("OfficeClaim", p => p.RequireClaim(System.Security.Claims.ClaimTypes.Role, "Office"));
                if (how == "default")
                    o.DefaultPolicy = new AuthorizationPolicyBuilder().RequireRole("Office").Build();
            }),
            decide: how switch
            {
                "policy" => g => g.RequireAuthorization("Office").AllowAnonymous(),
                "default" => g => g.RequireAuthorization().AllowAnonymous(),
                "claim" => g => g.RequireAuthorization("OfficeClaim").AllowAnonymous(),
                _ => g => g.RequireAuthorization(new AuthorizeAttribute { Roles = "Board, Office" }).AllowAnonymous(),
            });
        var t = await SeedAsync(app);
        await app.CreateRoleAsync("Office");
        await app.DoAsync("SetGroupRoles", new { id = t.Gdansk, roles = new[] { "Office" } });

        var locked = (await ReadAsync(app, "GetMyGroups", null, t.Eve)).EnumerateArray()
            .ToDictionary(g => g.GetProperty("name").GetString()!, g => g.GetProperty("locked").GetBoolean());
        Assert.Equal(new Dictionary<string, bool> { ["Finance"] = false, ["Gdansk"] = true }, locked);
        await RefusedAsync(app, HttpStatusCode.Conflict, "AddMyGroupMember", new { groupId = t.Gdansk, name = "carol" }, t.Eve);
        await RefusedAsync(app, HttpStatusCode.Conflict, "RemoveMyGroupMember", new { groupId = t.Gdansk, userId = t.Bob }, t.Eve);
    }

    [Fact]
    public async Task People_AreAdded_ByTheirWholeNameOrConfirmedEmail()
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);
        await app.PostAsync<IdResult>("CreateUser", new { userName = "dave", email = "dave@example.com", emailConfirmed = false });

        await OkAsync(app, "AddMyGroupMember", new { groupId = t.Finance, name = " Carol@Example.com " }, t.Eve);
        foreach (var name in new[] { "car", "nobody", "dave@example.com", "@" })
            await RefusedAsync(app, HttpStatusCode.NotFound, "AddMyGroupMember", new { groupId = t.Finance, name }, t.Eve);
        await OkAsync(app, "AddMyGroupMember", new { groupId = t.Finance, name = "dave" }, t.Eve);
    }

    [Fact]
    public async Task AnImportantChange_AsksWhoTheyAre()
    {
        await using var app = await StartAsync(askAgain: true);
        var t = await SeedAsync(app);
        await RefusedAsync(app, HttpStatusCode.PreconditionRequired, "RemoveMyGroupMember", new { groupId = t.Gdansk, userId = t.Bob }, t.Eve);
        Assert.Equal(HttpStatusCode.OK, (await MyAsync(app, "GetMyGroups", null, t.Eve)).StatusCode);
    }

    [Fact]
    public async Task OnlyAMember_IsMadeAnAdministrator_AndLeavingTheGroupEndsIt()
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);

        Assert.Equal(HttpStatusCode.NotFound, (await app.PostAsync("SetGroupAdmin", new { id = t.Finance, userId = t.Carol, admin = true })).StatusCode);
        var members = await app.PostAsync<JsonElement>("GetGroupMembers", new { id = t.Finance });
        Assert.True(members.GetProperty("items")[0].GetProperty("admin").GetBoolean());

        await app.DoAsync("SetGroupMember", new { id = t.Finance, userId = t.Eve, member = false });
        await app.DoAsync("SetGroupMember", new { id = t.Finance, userId = t.Eve, member = true });
        Assert.Equal(HttpStatusCode.Forbidden, (await MyAsync(app, "GetMyGroups", null, t.Eve)).StatusCode);
    }

    [Fact]
    public async Task TheyDoNotChange_AnAdministratorOfAnotherGroup()
    {
        await using var app = await StartAsync();
        var t = await SeedAsync(app);
        await app.DoAsync("SetGroupAdmin", new { id = t.Company, userId = t.Carol, admin = true });
        await app.DoAsync("SetGroupMember", new { id = t.Gdansk, userId = t.Carol, member = true });

        Assert.Contains("carol/Gdansk/False", await MembersAsync(app, t.Eve));
        await RefusedAsync(app, HttpStatusCode.Conflict, "RemoveMyGroupMember", new { groupId = t.Gdansk, userId = t.Carol }, t.Eve);
        await RefusedAsync(
            app, HttpStatusCode.Conflict, "MoveMyGroupMember", new { groupId = t.Gdansk, toGroupId = t.Finance, userId = t.Carol }, t.Eve);
    }

    private sealed record Seeded(string Company, string Finance, string Gdansk, string Sales, string Eve, string Bob, string Carol);

    /// <summary>Company > (Finance > Gdansk, Sales); eve administers Finance, bob is in Gdansk, carol in Sales and Company.</summary>
    private static async Task<Seeded> SeedAsync(TestApp app)
    {
        var company = await app.CreateGroupAsync("Company");
        var finance = await app.CreateGroupAsync("Finance", company);
        var t = new Seeded(
            company, finance, await app.CreateGroupAsync("Gdansk", finance), await app.CreateGroupAsync("Sales", company),
            await app.CreateUserAsync("eve", "eve@example.com", "Passw0rd!"), await app.CreateUserAsync("bob", "bob@example.com"),
            await app.CreateUserAsync("carol", "carol@example.com"));
        foreach (var (group, user) in new[] { (t.Finance, t.Eve), (t.Gdansk, t.Bob), (t.Sales, t.Carol), (t.Company, t.Carol) })
            await app.DoAsync("SetGroupMember", new { id = group, userId = user, member = true });
        await app.DoAsync("SetGroupAdmin", new { id = t.Finance, userId = t.Eve, admin = true });
        return t;
    }

    private static Task<TestApp> StartAsync(
        bool askAgain = false, bool admin = false, Action<IServiceCollection>? services = null,
        Action<Microsoft.AspNetCore.Routing.RouteGroupBuilder>? decide = null) => TestApp.StartAsync(
        services: s =>
        {
            if (askAgain)
                s.AddIdentityCore<AppUser>().AddSignInManager();
            services?.Invoke(s);
        },
        configure: x =>
        {
            x.GrantAllPermissionsTo("Admin");
            if (!admin)
                return;
            x.AddPermissions(
                new PermissionDefinition("auth.edit", "Users"), new PermissionDefinition("auth.view", "Users"),
                new PermissionDefinition("users.impersonate", "Users"));
            x.Options.ImpersonationPermission = "users.impersonate";
        },
        // Anonymous still wins, so that the tests can set things up.
        decide: decide ?? (admin ? g => g.RequirePermission("auth.view").AllowAnonymous() : null),
        endpoints: app => app.UseAuthWayGroups());

    private static async Task<string[]> MembersAsync(TestApp app, string asUser, string? groupId = null, string? search = null) =>
        [.. (await ReadAsync(app, "GetMyGroupMembers", new { groupId, search }, asUser)).GetProperty("items").EnumerateArray()
            .Select(m => $"{m.GetProperty("userName").GetString()}/{m.GetProperty("group").GetString()}/{m.GetProperty("canChange").GetBoolean()}")];

    private static async Task<JsonElement> ReadAsync(TestApp app, string request, object? body, string asUser) =>
        await (await MyAsync(app, request, body, asUser)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();

    private static Task OkAsync(TestApp app, string request, object body, string asUser) =>
        RefusedAsync(app, HttpStatusCode.NoContent, request, body, asUser);

    private static async Task RefusedAsync(TestApp app, HttpStatusCode status, string request, object body, string asUser) =>
        Assert.Equal(status, (await MyAsync(app, request, body, asUser)).StatusCode);

    private static Task<HttpResponseMessage> MyAsync(TestApp app, string request, object? body, string? asUser, string type = "Identity.Application")
    {
        var message = new HttpRequestMessage(HttpMethod.Post, $"/my-groups/api/{request}") { Content = JsonContent.Create(body ?? new { }) };
        if (asUser is not null)
            message.Headers.Add("X-User", asUser);
        message.Headers.Add("X-Type", type);
        return app.Client.SendAsync(message);
    }
}
