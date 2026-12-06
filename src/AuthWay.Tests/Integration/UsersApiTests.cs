using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>The panel's API over the application's own Identity.</summary>
public class UsersApiTests
{
    [Fact]
    public async Task Capabilities_DescribeTheApplicationsIdentity()
    {
        await using var app = await TestApp.StartAsync();

        var capabilities = await app.PostAsync<JsonElement>("GetCapabilities");

        Assert.Equal("AppUser", capabilities.GetProperty("userType").GetString());
        Assert.Equal("Guid", capabilities.GetProperty("keyType").GetString());
        Assert.False(capabilities.GetProperty("managed").GetBoolean());
        Assert.True(capabilities.GetProperty("roles").GetBoolean());
        Assert.True(capabilities.GetProperty("listUsers").GetBoolean());
    }

    [Fact]
    public async Task WithoutRolesInIdentity_RolesAreNotSupported()
    {
        await using var app = await TestApp.StartAsync(roles: false);

        var capabilities = await app.PostAsync<JsonElement>("GetCapabilities");
        var getRoles = await app.PostAsync("GetRoles");

        Assert.False(capabilities.GetProperty("roles").GetBoolean());
        Assert.Equal(HttpStatusCode.NotImplemented, getRoles.StatusCode);
    }

    [Fact]
    public async Task Users_AreSearchedByNameOrEmail_CaseInsensitively_AndPaged()
    {
        await using var app = await TestApp.StartAsync();
        await app.CreateUserAsync("alice", "alice@example.com");
        await app.CreateUserAsync("bob", "bob@sales.example.com");
        await app.CreateUserAsync("carol", "carol@sales.example.com");

        var byEmail = await app.PostAsync<JsonElement>("GetUsers", new { search = "SALES" });
        var page2 = await app.PostAsync<JsonElement>("GetUsers", new { page = 2, pageSize = 2 });

        Assert.Equal(2, byEmail.GetProperty("total").GetInt32());
        Assert.Equal(["bob", "carol"], Names(byEmail));
        Assert.Equal(3, page2.GetProperty("total").GetInt32());
        Assert.Equal(["carol"], Names(page2));
    }

    [Fact]
    public async Task CreateUser_ReportsIdentityErrorsPerField()
    {
        await using var app = await TestApp.StartAsync();
        await app.CreateUserAsync("alice");

        var duplicate = await app.PostAsync("CreateUser", new { userName = "alice" });
        var weakPassword = await app.PostAsync("CreateUser", new { userName = "bob", password = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.True((await Problem(duplicate)).GetProperty("errors").TryGetProperty("userName", out _));
        Assert.True((await Problem(weakPassword)).GetProperty("errors").TryGetProperty("password", out _));
    }

    [Fact]
    public async Task UpdateUser_ChangesTheProfile()
    {
        await using var app = await TestApp.StartAsync();
        var id = await app.CreateUserAsync("alice", "alice@example.com");

        var response = await app.PostAsync("UpdateUser",
            new { id, userName = "alice.smith", email = "alice@new.example.com", emailConfirmed = false, phoneNumber = "+48 600 000 000" });
        var user = await app.PostAsync<JsonElement>("GetUser", new { id });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("alice.smith", user.GetProperty("user").GetProperty("userName").GetString());
        Assert.Equal("alice@new.example.com", user.GetProperty("user").GetProperty("email").GetString());
        Assert.False(user.GetProperty("user").GetProperty("emailConfirmed").GetBoolean());
        Assert.Equal("+48 600 000 000", user.GetProperty("phoneNumber").GetString());
    }

    [Fact]
    public async Task GetUser_ShowsTheApplicationsOwnFields()
    {
        await using var app = await TestApp.StartAsync();
        var id = await app.CreateUserAsync("alice");

        var user = await app.PostAsync<JsonElement>("GetUser", new { id });

        var fields = user.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(["FirstName", "Department"], fields);
        Assert.Equal([null, "Team"], user.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("label").GetString()));
    }

    [Fact]
    public async Task LockedUsers_AreFiltered_AndUnlocked()
    {
        await using var app = await TestApp.StartAsync();
        var alice = await app.CreateUserAsync("alice");
        await app.CreateUserAsync("bob");

        Assert.Equal(HttpStatusCode.NoContent, (await app.PostAsync("LockUser", new { id = alice, until = (DateTimeOffset?)null })).StatusCode);
        var locked = await app.PostAsync<JsonElement>("GetUsers", new { filter = "locked" });
        await app.PostAsync("UnlockUser", new { id = alice });
        var lockedAfter = await app.PostAsync<JsonElement>("GetUsers", new { filter = "locked" });

        Assert.Equal(["alice"], Names(locked));
        Assert.True(locked.GetProperty("items")[0].GetProperty("locked").GetBoolean());
        Assert.Equal(0, lockedAfter.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task UsersThatNeedAttention_AreLockedOrUnconfirmed()
    {
        await using var app = await TestApp.StartAsync();
        var alice = await app.CreateUserAsync("alice");
        var bob = await app.CreateUserAsync("bob");
        var carol = await app.CreateUserAsync("carol");
        foreach (var (id, name) in new[] { (alice, "alice"), (carol, "carol") })
            await app.PostAsync("UpdateUser", new { id, userName = name, email = $"{name}@example.com", emailConfirmed = true });
        await app.PostAsync("UpdateUser", new { id = bob, userName = "bob", email = "bob@example.com", emailConfirmed = false });
        await app.PostAsync("LockUser", new { id = alice, until = (DateTimeOffset?)null });

        var found = await app.PostAsync<JsonElement>("GetUsers", new { filter = "attention" });

        Assert.Equal(["alice", "bob"], Names(found));
    }

    [Fact]
    public async Task Lock_InThePast_IsRejected()
    {
        await using var app = await TestApp.StartAsync();
        var id = await app.CreateUserAsync("alice");

        var response = await app.PostAsync("LockUser", new { id, until = DateTimeOffset.UtcNow.AddMinutes(-1) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Administrators_CannotLockOrDeleteThemselves()
    {
        await using var app = await TestApp.StartAsync();
        var id = await app.CreateUserAsync("admin");

        var lockSelf = await app.PostAsync("LockUser", new { id }, asUser: id);
        var deleteSelf = await app.PostAsync("DeleteUser", new { id }, asUser: id);
        var deleteOther = await app.PostAsync("DeleteUser", new { id }, asUser: Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.Conflict, lockSelf.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deleteSelf.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleteOther.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.PostAsync("GetUser", new { id })).StatusCode);
    }

    [Fact]
    public async Task Roles_AreCreated_Assigned_Counted_Renamed_AndDeleted()
    {
        await using var app = await TestApp.StartAsync();
        var alice = await app.CreateUserAsync("alice");
        await app.CreateUserAsync("bob");
        var admin = (await app.PostAsync<IdResult>("CreateRole", new { name = "Admin" })).Id;
        await app.PostAsync<IdResult>("CreateRole", new { name = "Editor" });

        await app.PostAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin", "Editor" } });
        await app.PostAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin" } });
        var roles = await app.PostAsync<JsonElement>("GetRoles");
        var admins = await app.PostAsync<JsonElement>("GetUsers", new { role = "Admin" });
        await app.PostAsync("RenameRole", new { id = admin, name = "Administrator" });
        var user = await app.PostAsync<JsonElement>("GetUser", new { id = alice });
        await app.PostAsync("DeleteRole", new { id = admin });
        var userAfter = await app.PostAsync<JsonElement>("GetUser", new { id = alice });

        Assert.Equal(
            ["Admin:1", "Editor:0"],
            roles.EnumerateArray().Select(r => $"{r.GetProperty("name").GetString()}:{r.GetProperty("users").GetInt32()}"));
        Assert.Equal(["alice"], Names(admins));
        Assert.Equal(["Administrator"], user.GetProperty("user").GetProperty("roles").EnumerateArray().Select(r => r.GetString()!));
        Assert.Empty(userAfter.GetProperty("user").GetProperty("roles").EnumerateArray());
    }

    [Fact]
    public async Task SetUserRoles_WithAnUnknownRole_IsRejected()
    {
        await using var app = await TestApp.StartAsync();
        var id = await app.CreateUserAsync("alice");

        var response = await app.PostAsync("SetUserRoles", new { id, roles = new[] { "Nope" } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await Problem(response)).GetProperty("errors").TryGetProperty("roles", out _));
    }

    [Fact]
    public async Task CreateRole_Twice_ReportsTheName()
    {
        await using var app = await TestApp.StartAsync();
        await app.PostAsync<IdResult>("CreateRole", new { name = "Admin" });

        var response = await app.PostAsync("CreateRole", new { name = "admin" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await Problem(response)).GetProperty("errors").TryGetProperty("name", out _));
    }

    private static string[] Names(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(u => u.GetProperty("userName").GetString()!).ToArray();

    private static async Task<JsonElement> Problem(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();
}
