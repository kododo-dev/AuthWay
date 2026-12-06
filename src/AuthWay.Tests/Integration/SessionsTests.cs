using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Events;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>Sessions behind Identity's cookie, and the events of signing in, with real cookies.</summary>
public class SessionsTests
{
    private const string Password = "Passw0rd!";

    [Fact]
    public async Task ARevokedSession_EndsAtOnce_AndTheOthersStay()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", password: Password);
        var laptop = new Browser(app, "Laptop");
        var phone = new Browser(app, "Phone");
        await laptop.SignInAsync("alice");
        await phone.SignInAsync("alice");
        Assert.Equal("alice", await laptop.WhoAsync());
        Assert.Equal("alice", await phone.WhoAsync());

        var sessions = await SessionsAsync(app, alice);
        Assert.Equal(["Laptop", "Phone"], sessions.Select(s => s.UserAgent!).Order());
        await app.DoAsync("RevokeSession", new { userId = alice, sessionId = sessions.Single(s => s.UserAgent == "Laptop").Id });

        Assert.Equal("", await laptop.WhoAsync());
        Assert.Equal("alice", await phone.WhoAsync());
    }

    [Fact]
    public async Task ASessionOfAnotherUser_IsNotFound()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", password: Password);
        var bob = await app.CreateUserAsync("bob", password: Password);
        var browser = new Browser(app);
        await browser.SignInAsync("alice");
        var session = Assert.Single(await SessionsAsync(app, alice));

        var response = await app.PostAsync("RevokeSession", new { userId = bob, sessionId = session.Id });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("alice", await browser.WhoAsync());
    }

    [Theory]
    [InlineData("SignOutEverywhere")]
    [InlineData("LockUser")]
    [InlineData("DeleteUser")]
    public async Task EverySession_Ends(string request)
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", password: Password);
        var one = new Browser(app);
        var two = new Browser(app);
        await one.SignInAsync("alice");
        await two.SignInAsync("alice");

        await app.DoAsync(request, new { id = alice });

        Assert.Equal("", await one.WhoAsync());
        Assert.Equal("", await two.WhoAsync());
    }

    [Fact]
    public async Task SigningOut_EndsTheSession_AlsoForACopyOfTheCookie()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", password: Password);
        var browser = new Browser(app);
        await browser.SignInAsync("alice");
        var copy = new Browser(app) { Cookie = browser.Cookie };

        await browser.GetAsync("/sign-out");

        Assert.Equal("", await copy.WhoAsync());
        Assert.Empty(await SessionsAsync(app, alice));
    }

    [Fact]
    public async Task ChangingThePassword_EndsTheOtherSessions()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", password: Password);
        var here = new Browser(app);
        var there = new Browser(app);
        await here.SignInAsync("alice");
        await there.SignInAsync("alice");

        Assert.Equal("ok", await here.GetAsync("/change-password"));

        Assert.Equal("alice", await here.WhoAsync());
        Assert.Equal("", await there.WhoAsync());
        Assert.Equal(1, await CountAsync(app, "account.password_changed"));
        Assert.Equal(2, await CountAsync(app, "signin.succeeded"));
    }

    /// <summary>A cookie planted in the browser of someone who then signs in must not become theirs.</summary>
    [Fact]
    public async Task SigningInOverTheSessionOfAnother_GetsANewKey()
    {
        await using var app = await StartAsync();
        var mallory = await app.CreateUserAsync("mallory", password: Password);
        var alice = await app.CreateUserAsync("alice", password: Password);
        var attacker = new Browser(app);
        await attacker.SignInAsync("mallory");
        var victim = new Browser(app) { Cookie = attacker.Cookie };

        await victim.SignInAsync("alice");

        Assert.Equal("alice", await victim.WhoAsync());
        Assert.Equal("", await attacker.WhoAsync());
        Assert.Empty(await SessionsAsync(app, mallory));
        Assert.Single(await SessionsAsync(app, alice));
        Assert.Equal("alice", await victim.WhoAsync());
    }

    [Fact]
    public async Task TheDatabase_HasNoKeysOfSessions()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", password: Password);
        await new Browser(app).SignInAsync("alice");

        await using var scope = app.App.Services.CreateAsyncScope();
        var session = await scope.ServiceProvider.GetRequiredService<AuthWayDbContext<Guid>>().Sessions.SingleAsync();

        Assert.Equal(32, session.KeyHash.Length);
        Assert.DoesNotContain("alice", System.Text.Encoding.UTF8.GetString(session.Ticket));
    }

    [Fact]
    public async Task TheCurrentSession_IsMarked()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", password: Password);
        var browser = new Browser(app);
        await browser.SignInAsync("alice");
        await new Browser(app).SignInAsync("alice");

        var message = new HttpRequestMessage(HttpMethod.Post, "/auth/api/GetSessions") { Content = JsonContent.Create(new { userId = alice }) };
        message.Headers.Add("Cookie", browser.Cookie);
        var sessions = (await (await app.Client.SendAsync(message)).Content.ReadFromJsonAsync<UserSession[]>())!;

        Assert.Equal(2, sessions.Length);
        Assert.Single(sessions, s => s.IsCurrent);
    }

    [Fact]
    public async Task WithoutSessions_TheCookieIsIdentitysOwn()
    {
        await using var app = await StartAsync(sessions: false);
        var alice = await app.CreateUserAsync("alice", password: Password);
        var browser = new Browser(app);
        await browser.SignInAsync("alice");

        Assert.Equal("alice", await browser.WhoAsync());
        Assert.Empty(await SessionsAsync(app, alice));
        Assert.Equal(1, await CountAsync(app, "signin.succeeded"));
    }

    [Fact]
    public async Task SignIns_AreRecorded_WithTheReasonTheyFailed()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", password: Password);
        var browser = new Browser(app, "Laptop");
        await browser.SignInAsync("alice", "wrong");
        await browser.SignInAsync("hunter2");
        await browser.SignInAsync("alice");
        await browser.GetAsync("/sign-out");
        for (var i = 0; i < 4; i++)
            await browser.SignInAsync("alice", "wrong");

        var events = (await EventsAsync(app, new { category = "signin" })).Reverse().ToArray();

        Assert.Equal(
            [
                "signin.failed:wrong password", "signin.failed:unknown user", "signin.succeeded:", "signin.signed_out:",
                "signin.failed:wrong password", "signin.failed:wrong password", "signin.failed:locked", "signin.failed:locked",
            ],
            events.Select(e => $"{e.Type}:{e.Details?.GetValueOrDefault("reason")}"));
        Assert.Equal("Laptop", events[0].UserAgent);
        Assert.Null(events[1].UserName);
        Assert.DoesNotContain("hunter2", JsonSerializer.Serialize(events));
        Assert.Equal(1, await CountAsync(app, "user.locked_out"));
    }

    [Fact]
    public async Task Activity_CountsSignInsAndFailures_InTheCurrentHour()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", password: Password);
        var browser = new Browser(app, "Laptop");
        await browser.SignInAsync("alice", "wrong");
        await browser.SignInAsync("alice");

        var activity = await app.PostAsync<ActivityDto>("GetActivity", new { });

        Assert.Equal(24, activity.SignIns.Length);
        Assert.Equal(1, activity.SignIns[^1]);
        Assert.Equal(1, activity.Failed[^1]);
        Assert.Equal(2, activity.SignIns.Sum() + activity.Failed.Sum());
        Assert.True(DateTime.UtcNow - activity.From < TimeSpan.FromHours(24));
    }

    private sealed record ActivityDto(DateTime From, int[] SignIns, int[] Failed);

    [Fact]
    public async Task ChangesInThePanel_AreRecordedOnce_WithWhoMadeThem()
    {
        await using var app = await TestApp.StartAsync();
        var admin = await app.CreateUserAsync("admin");
        var alice = await app.CreateUserAsync("alice");
        await app.CreateRoleAsync("Clerk");
        await app.PostAsync("SetUserRoles", new { id = alice, roles = new[] { "Clerk" } }, asUser: admin);
        await app.PostAsync("SetUserRoles", new { id = alice, roles = new[] { "Clerk" } }, asUser: admin);
        var group = await app.CreateGroupAsync("Sales");
        await app.DoAsync("SetGroupMember", new { id = group, userId = alice, member = true });
        await app.DoAsync("UpdateUser", new { id = alice, userName = "alice", email = "a@example.com", emailConfirmed = true });
        await app.DoAsync("DeleteGroup", new { id = group, deleteChildren = false });
        await app.DoAsync("DeleteUser", new { id = alice });

        var all = (await EventsAsync(app, new { })).Reverse().ToArray();
        var ofAdmin = await EventsAsync(app, new { userId = admin });

        Assert.Equal(
            [
                "user.created", "user.created", "role.created", "user.roles_changed", "group.created", "group.member_added",
                "user.updated", "group.deleted", "user.deleted",
            ],
            all.Select(e => e.Type));
        Assert.Equal("Clerk", all[3].Details!["added"]);
        Assert.Equal("email, email confirmed", all[6].Details!["changed"]);
        Assert.Equal("alice", all[8].UserName);
        Assert.Equal(["user.roles_changed", "user.created"], ofAdmin.Select(e => e.Type));
        Assert.Equal(admin, ofAdmin[0].ActorId);
    }

    [Fact]
    public async Task ChangesByTheApplication_AreRecorded_AndApplyAtOnce()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", password: Password);
        var clerk = await app.CreateRoleAsync("Clerk");
        await app.DoAsync("SetRolePermission", new { roleId = clerk, permission = "orders", granted = true });
        var checker = app.App.Services.GetRequiredService<IPermissionChecker>();
        Assert.False(await checker.HasPermissionAsync(alice, "orders"));

        await using (var scope = app.App.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = (await users.FindByIdAsync(alice))!;
            await users.AddToRoleAsync(user, "Clerk");
            await users.SetTwoFactorEnabledAsync(user, true);
        }

        Assert.True(await checker.HasPermissionAsync(alice, "orders"));
        Assert.Equal(1, await CountAsync(app, "user.roles_changed"));
        Assert.Equal(1, await CountAsync(app, "account.two_factor_enabled"));
    }

    [Fact]
    public async Task Maintenance_DeletesExpiredSessionsAndOldEvents()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", password: Password);
        await new Browser(app).SignInAsync("alice");
        await new Browser(app).SignInAsync("alice");
        await using var scope = app.App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthWayDbContext<Guid>>();
        (await db.Sessions.FirstAsync()).ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        (await db.SecurityEvents.FirstAsync(e => e.Type == "user.created")).Time = DateTime.UtcNow.AddDays(-91);
        await db.SaveChangesAsync();

        await new Maintenance<Guid>(
            app.App.Services.GetRequiredService<IServiceScopeFactory>(),
            app.App.Services.GetRequiredService<AuthWayOptions>(),
            NullLogger<Maintenance<Guid>>.Instance).CleanAsync(default);

        Assert.Equal(1, await db.Sessions.CountAsync());
        Assert.Equal(0, await CountAsync(app, "user.created"));
        Assert.Equal(2, await CountAsync(app, "signin.succeeded"));
    }

    [Fact]
    public async Task ClientDetails_CanBeLeftOut()
    {
        await using var app = await StartAsync(configure: x => x.Options.RecordClientDetails = false);
        var alice = await app.CreateUserAsync("alice", password: Password);
        await new Browser(app, "Laptop").SignInAsync("alice");

        Assert.Null(Assert.Single(await SessionsAsync(app, alice)).UserAgent);
        Assert.All(await EventsAsync(app, new { }), e => Assert.Null(e.UserAgent));
    }

    [Fact]
    public async Task SessionsWithoutADatabase_AreRejected() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestApp.StartAsync(database: false, configure: x => x.AddSessions()));

    private static Task<TestApp> StartAsync(bool sessions = true, Action<AuthWayBuilder>? configure = null) =>
        TestApp.StartAsync(
            services: s =>
            {
                s.AddIdentityCore<AppUser>(o => o.Lockout.MaxFailedAccessAttempts = 3).AddSignInManager();
                s.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
            },
            configure: x =>
            {
                if (sessions)
                    x.AddSessions();
                x.AddPermissions(new PermissionDefinition("orders", "Orders"));
                configure?.Invoke(x);
            },
            endpoints: app =>
            {
                app.MapGet("/sign-in", async (string user, string password, SignInManager<AppUser> signIn) =>
                    (await signIn.PasswordSignInAsync(user, password, false, lockoutOnFailure: true)).ToString());
                app.MapGet("/sign-out", (SignInManager<AppUser> signIn) => signIn.SignOutAsync());
                app.MapGet("/who", (HttpContext context) => context.User.Identity?.Name ?? "");
                app.MapGet("/change-password", async (
                    HttpContext context, UserManager<AppUser> users, SignInManager<AppUser> signIn) =>
                {
                    var user = (await users.GetUserAsync(context.User))!;
                    var result = await users.ChangePasswordAsync(user, Password, "N3w-Passw0rd!");
                    await signIn.RefreshSignInAsync(user);
                    return result.Succeeded ? "ok" : result.ToString();
                });
            });

    private static Task<UserSession[]> SessionsAsync(TestApp app, string userId) =>
        app.PostAsync<UserSession[]>("GetSessions", new { userId });

    private static async Task<EventInfo[]> EventsAsync(TestApp app, object query) =>
        (await app.PostAsync<EventPage>("GetEvents", query)).Items;

    private static async Task<int> CountAsync(TestApp app, string type) =>
        (await EventsAsync(app, new { pageSize = 200 })).Count(e => e.Type == type);

    /// <summary>Keeps the cookie of the last response.</summary>
    private sealed class Browser(TestApp app, string name = "Browser")
    {
        public string Cookie { get; set; } = "";

        public Task<string> WhoAsync() => GetAsync("/who");

        public Task<string> SignInAsync(string user, string password = Password) =>
            GetAsync($"/sign-in?user={user}&password={Uri.EscapeDataString(password)}");

        public async Task<string> GetAsync(string url)
        {
            var message = new HttpRequestMessage(HttpMethod.Get, url);
            message.Headers.Add("User-Agent", name);
            if (Cookie.Length > 0)
                message.Headers.Add("Cookie", Cookie);
            var response = await app.Client.SendAsync(message);
            if (response.Headers.TryGetValues("Set-Cookie", out var cookies)
                && cookies.LastOrDefault(c => c.StartsWith(".AspNetCore.Identity.Application=")) is { } cookie)
                Cookie = cookie.Split(';')[0];
            return await response.Content.ReadAsStringAsync();
        }
    }
}
