using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kododo.AuthWay.Account;
using Kododo.AuthWay.Identity;
using Kododo.AuthWay.UI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>Acting as another user, confirming who one is, looking without changing, and the settings of signing in.</summary>
public class PanelAccessTests
{
    private const string Password = "Passw0rd!";

    [Fact]
    public async Task AnAdministrator_ActsAsAUser_AndComesBack()
    {
        await using var app = await StartAsync();
        var (admin, alice) = await UsersAsync(app);
        var browser = await SignedInAsync(app, "admin");

        Assert.True((await browser.CapabilitiesAsync()).GetProperty("canImpersonate").GetBoolean());
        await browser.ConfirmAsync();
        var response = await browser.PostAsync("Impersonate", new { id = alice, reason = "Ticket 7", returnUrl = "/auth/user/1" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("alice", await browser.TextAsync("/who"));
        Assert.Equal("admin", await browser.TextAsync("/actor"));

        var capabilities = await browser.CapabilitiesAsync();
        Assert.False(capabilities.GetProperty("canEdit").GetBoolean());
        Assert.False(capabilities.GetProperty("canImpersonate").GetBoolean());
        Assert.Equal("alice", capabilities.GetProperty("actingAs").GetProperty("userName").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync("LockUser", new { id = admin })).StatusCode);

        // The administrator was there, the user was not.
        Assert.Equal(JsonValueKind.Null, (await app.PostAsync<JsonElement>("GetUser", new { id = alice })).GetProperty("lastSeenAt").ValueKind);
        Assert.Equal(JsonValueKind.String, (await app.PostAsync<JsonElement>("GetUser", new { id = admin })).GetProperty("lastSeenAt").ValueKind);

        response = await browser.PostFormAsync("/account/impersonation/end");
        Assert.Equal("/auth/user/1", response.Headers.Location!.OriginalString);
        Assert.Equal("admin", await browser.TextAsync("/who"));
        Assert.Equal("", await browser.TextAsync("/actor"));

        var events = await EventsAsync(app);
        var started = events.Single(e => e.Type == "impersonation.started");
        Assert.Equal((alice, admin, "Ticket 7"), (started.UserId, started.ActorId, started.Details!["reason"]));
        Assert.Contains(events, e => e.Type == "impersonation.action" && e.ActorId == admin && e.UserId == alice
            && e.Details!["request"] == "POST /auth/api/LockUser" && e.Details["as"] == "alice");
        Assert.DoesNotContain(events, e => e.Details?.GetValueOrDefault("request")?.Contains("Get") is true);
        Assert.Contains(events, e => e.Type == "impersonation.ended" && e.ActorId == admin);
        Assert.Equal(1, events.Count(e => e.Type == "signin.succeeded"));
        var mail = Assert.Single(app.App.Services.GetRequiredService<Mailbox>().Sent);
        Assert.Equal("alice@example.com", mail.To);
        Assert.Contains("admin", mail.Text);
    }

    [Fact]
    public async Task ActingAsAUser_AndComingBack_IsNoNewSignIn()
    {
        await using var app = await StartAsync();
        var (_, alice) = await UsersAsync(app);
        var browser = new Browser(app);
        await browser.GetAsync("/sign-in-earlier?name=admin&minutes=20");
        await browser.ConfirmAsync();
        var signedIn = await browser.TextAsync("/signed-in");
        Assert.True(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(signedIn) >= 19 * 60);

        await browser.PostAsync("Impersonate", new { id = alice, reason = "x" });
        Assert.Equal("alice", await browser.TextAsync("/who"));
        Assert.Equal(signedIn, await browser.TextAsync("/signed-in"));
        await browser.PostFormAsync("/account/impersonation/end");

        // Otherwise the account pages, and max_age of OpenID Connect, would take it for a sign-in just now.
        Assert.Equal("admin", await browser.TextAsync("/who"));
        Assert.Equal(signedIn, await browser.TextAsync("/signed-in"));
    }

    [Fact]
    public async Task TheOldCookie_IsWorthNothing_AfterComingBack()
    {
        await using var app = await StartAsync();
        var (_, alice) = await UsersAsync(app);
        var browser = await SignedInAsync(app, "admin");
        var before = browser.Copy();
        await browser.ConfirmAsync();
        await browser.PostAsync("Impersonate", new { id = alice, reason = "x" });
        var during = browser.Copy();
        await browser.PostFormAsync("/account/impersonation/end");

        Assert.Equal("", await before.TextAsync("/who"));
        Assert.Equal("", await during.TextAsync("/who"));
        Assert.Equal("admin", await browser.TextAsync("/who"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActingAsAUser_OutlivesTheSecurityStampCheck(bool sessions)
    {
        await using var app = await StartAsync(sessions: sessions);
        var (_, alice) = await UsersAsync(app);
        var browser = await SignedInAsync(app, "admin");
        await browser.ConfirmAsync();
        await browser.PostAsync("Impersonate", new { id = alice, reason = "x" });

        // The stamp is checked on every request here, which makes the claims anew.
        for (var i = 0; i < 3; i++)
            Assert.Equal("admin", await browser.TextAsync("/actor"));
    }

    [Theory]
    [InlineData("LockUser")]
    [InlineData("SignOutEverywhere")]
    [InlineData("role")]
    public async Task ActingAsAUser_Ends_WhenTheAdministratorMayNoLonger(string how)
    {
        await using var app = await StartAsync();
        var (admin, alice) = await UsersAsync(app);
        var browser = await SignedInAsync(app, "admin");
        await browser.ConfirmAsync();
        await browser.PostAsync("Impersonate", new { id = alice, reason = "x" });

        if (how == "role")
            await app.DoAsync("SetUserRoles", new { id = admin, roles = Array.Empty<string>() });
        else
            await app.DoAsync(how, new { id = admin });

        Assert.Equal("", await browser.TextAsync("/who"));
        var response = await browser.PostFormAsync("/account/impersonation/end");
        Assert.Equal("/", response.Headers.Location!.OriginalString);
        Assert.Equal("", await browser.TextAsync("/who"));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    public async Task ActingAsAUser_EndsByItself(int minutes, bool goesOn)
    {
        await using var app = await StartAsync();
        var (admin, alice) = await UsersAsync(app);
        await using var scope = app.App.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var principal = await scope.ServiceProvider.GetRequiredService<SignInManager<AppUser>>()
            .CreateUserPrincipalAsync((await users.FindByIdAsync(alice))!);
        var properties = new AuthenticationProperties();
        properties.Items[ImpersonationTicket.Actor] = admin;
        properties.Items[ImpersonationTicket.Stamp] = await users.GetSecurityStampAsync((await users.FindByIdAsync(admin))!);
        properties.Items[ImpersonationTicket.Ends] = DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeSeconds().ToString();

        var checkedPrincipal = await scope.ServiceProvider.GetRequiredService<IImpersonator>().CheckAsync(principal, properties);

        Assert.Equal(goesOn ? admin : null, checkedPrincipal?.GetImpersonation()?.ActorId);
    }

    [Fact]
    public async Task NobodyActsAsAUser_WithMoreAccess()
    {
        await using var app = await StartAsync();
        var (admin, alice) = await UsersAsync(app);
        var helper = await app.CreateUserAsync("helper", "helper@example.com", Password);
        var helpers = await app.CreateRoleAsync("Helpers");
        var editors = await app.CreateRoleAsync("Editors");
        await app.DoAsync("SetRolePermission", new { roleId = helpers, permission = "users.impersonate", granted = true });
        await app.DoAsync("SetRolePermission", new { roleId = editors, permission = "orders.edit", granted = true });
        await app.DoAsync("SetUserRoles", new { id = helper, roles = new[] { "Helpers" } });
        var browser = await SignedInAsync(app, "helper");
        await browser.ConfirmAsync();

        Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync("Impersonate", new { id = admin, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync("Impersonate", new { id = helper, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("Impersonate", new { id = alice, reason = " " })).StatusCode);
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Editors" } });
        Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync("Impersonate", new { id = alice, reason = "x" })).StatusCode);
        await app.DoAsync("SetUserRoles", new { id = alice, roles = Array.Empty<string>() });
        await app.DoAsync("LockUser", new { id = alice });
        Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync("Impersonate", new { id = alice, reason = "x" })).StatusCode);
        await app.DoAsync("UnlockUser", new { id = alice });
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("Impersonate", new { id = alice, reason = "x" })).StatusCode);
    }

    [Fact]
    public async Task NobodyActsAsAUser_WithMoreRoles_AlsoFromAGroup_UnlessTheyHaveEveryPermission()
    {
        await using var app = await StartAsync();
        var (_, alice) = await UsersAsync(app);
        var helper = await app.CreateUserAsync("helper", "helper@example.com", Password);
        var helpers = await app.CreateRoleAsync("Helpers");
        await app.CreateRoleAsync("Auditors");
        await app.DoAsync("SetRolePermission", new { roleId = helpers, permission = "users.impersonate", granted = true });
        await app.DoAsync("SetUserRoles", new { id = helper, roles = new[] { "Helpers" } });
        var browser = await SignedInAsync(app, "helper");
        await browser.ConfirmAsync();

        // A role without permissions, which the application may check by name.
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Auditors" } });
        Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync("Impersonate", new { id = alice, reason = "x" })).StatusCode);

        await app.DoAsync("SetUserRoles", new { id = alice, roles = Array.Empty<string>() });
        var group = await app.CreateGroupAsync("Audit");
        await app.DoAsync("SetGroupRoles", new { id = group, roles = new[] { "Auditors" } });
        await app.DoAsync("SetGroupMember", new { id = group, userId = alice, member = true });
        Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync("Impersonate", new { id = alice, reason = "x" })).StatusCode);

        // The same role, here from the user's own roles.
        await app.DoAsync("SetUserRoles", new { id = helper, roles = new[] { "Helpers", "Auditors" } });
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("Impersonate", new { id = alice, reason = "x" })).StatusCode);

        var full = await SignedInAsync(app, "admin");
        await full.ConfirmAsync();
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Auditors" } });
        Assert.Equal(HttpStatusCode.OK, (await full.PostAsync("Impersonate", new { id = alice, reason = "x" })).StatusCode);
    }

    [Fact]
    public async Task WithoutThePermission_OrAnonymous_NobodyActsAsOthers()
    {
        await using var app = await StartAsync();
        var (_, alice) = await UsersAsync(app);
        await app.CreateUserAsync("bob", "bob@example.com", Password);
        var browser = await SignedInAsync(app, "bob");
        await browser.ConfirmAsync();

        Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync("Impersonate", new { id = alice, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("Impersonate", new { id = alice, reason = "x" })).StatusCode);
        Assert.Equal("bob", await browser.TextAsync("/who"));
    }

    [Fact]
    public async Task OnSomeoneElsesAccount_OnlyTheOverviewIsShown()
    {
        await using var app = await StartAsync();
        var (_, alice) = await UsersAsync(app);
        var browser = await SignedInAsync(app, "admin");
        await browser.ConfirmAsync();
        await browser.PostAsync("Impersonate", new { id = alice, reason = "x" });

        Assert.Contains("someone else", await browser.TextAsync("/account"));
        foreach (var page in new[] { "profile", "password", "two-factor", "passkeys", "logins", "personal-data" })
        {
            var response = await browser.GetAsync($"/account/{page}");
            Assert.Equal((page, "/account"), (page, response.Headers.Location?.OriginalString));
        }
        var html = await browser.TextAsync("/account");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"(.+?)\"").Groups[1].Value;
        var changed = await browser.PostFormAsync("/account/password", new()
        {
            ["__RequestVerificationToken"] = token, ["CurrentPassword"] = Password, ["Password"] = "Other-Passw0rd!", ["Repeated"] = "Other-Passw0rd!",
        });
        Assert.Equal("/account", changed.Headers.Location?.OriginalString);
        await SignedInAsync(app, "alice");

        Assert.Contains("\"seconds\":", await browser.TextAsync("/account/impersonation.js"));
        Assert.Equal("", await (await SignedInAsync(app, "alice")).TextAsync("/account/impersonation.js"));
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostFormAsync("/account/impersonation/end", site: "cross-site")).StatusCode);
    }

    [Fact]
    public async Task AnImportantChange_AsksForThePassword_Once()
    {
        await using var app = await StartAsync();
        var (admin, alice) = await UsersAsync(app);
        var browser = await SignedInAsync(app, "admin");

        // A light one does not ask.
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("UnlockUser", new { id = alice })).StatusCode);
        var asked = await browser.PostAsync("DeleteUser", new { id = alice });
        Assert.Equal((HttpStatusCode)428, asked.StatusCode);
        Assert.Contains("\"confirm\":[\"password\"]", await asked.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("Confirm", new { password = "wrong" })).StatusCode);
        Assert.Equal((HttpStatusCode)428, (await browser.PostAsync("DeleteUser", new { id = alice })).StatusCode);
        await browser.ConfirmAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("DeleteUser", new { id = alice })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("CreateUser", new { userName = "carol", emailConfirmed = true })).StatusCode);
        Assert.Contains(await EventsAsync(app), e => e.Type == "signin.failed" && e.UserId == admin);
    }

    [Fact]
    public async Task AConfirmation_IsOnlyForItsUser_AndItsSession()
    {
        await using var app = await StartAsync();
        var (_, alice) = await UsersAsync(app);
        var browser = await SignedInAsync(app, "admin");
        await browser.ConfirmAsync();
        var confirmed = browser.Cookies[".AuthWay.Confirmed"];

        foreach (var name in new[] { "alice", "admin" })
        {
            var other = await SignedInAsync(app, name);
            other.Cookies[".AuthWay.Confirmed"] = confirmed;
            Assert.Equal((HttpStatusCode)428, (await other.PostAsync("DeleteUser", new { id = alice })).StatusCode);
        }
    }

    [Fact]
    public async Task WrongPasswords_LockTheAccount()
    {
        await using var app = await StartAsync();
        await UsersAsync(app);
        var browser = await SignedInAsync(app, "admin");

        for (var i = 0; i < 5; i++)
            await browser.PostAsync("Confirm", new { password = "wrong" });

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("Confirm", new { password = Password })).StatusCode);
    }

    [Fact]
    public async Task NobodyIsAsked_WhenItIsOff_OrThereIsNothingToAskFor()
    {
        await using (var app = await StartAsync(configure: x => x.Options.ReauthenticationTime = TimeSpan.Zero))
        {
            var (_, alice) = await UsersAsync(app);
            Assert.Equal(HttpStatusCode.NoContent, (await (await SignedInAsync(app, "admin")).PostAsync("DeleteUser", new { id = alice })).StatusCode);
        }
        await using (var app = await StartAsync())
        {
            var (_, alice) = await UsersAsync(app);
            await app.CreateUserAsync("external", "external@example.com");
            var browser = new Browser(app);
            await browser.GetAsync("/sign-in?name=external");
            Assert.Equal("external", await browser.TextAsync("/who"));
            Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("DeleteUser", new { id = alice })).StatusCode);
        }
    }

    [Fact]
    public async Task WithoutThePermissionToEdit_OneOnlyLooks()
    {
        await using var app = await StartAsync(editPermission: "users.edit", decide: g => g.RequireAuthorization());
        var users = app.App.Services.CreateScope().ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var roles = app.App.Services.CreateScope().ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        await roles.CreateAsync(new IdentityRole<Guid>("Admin"));
        var boss = new AppUser { UserName = "boss", EmailConfirmed = true };
        await users.CreateAsync(boss, Password);
        await users.AddToRoleAsync(boss, "Admin");
        await users.CreateAsync(new AppUser { UserName = "viewer" }, Password);

        var viewer = await SignedInAsync(app, "viewer");
        await viewer.ConfirmAsync();
        Assert.False((await viewer.CapabilitiesAsync()).GetProperty("canEdit").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await viewer.PostAsync("GetUsers", new { page = 1, pageSize = 10 })).StatusCode);
        var checkedRequests = 0;
        foreach (var directory in typeof(UI.EndpointRouteBuilderExtensions).Assembly.GetTypes()
                     .Where(t => t.GetInterfaces().Any(i => i.Namespace == "Kododo.Reiho.AspNetCore.API" && i.Name.StartsWith("IRequest", StringComparison.Ordinal)
                         && !i.Name.StartsWith("IRequestHandler", StringComparison.Ordinal)))
                     .Select(t => t.Name)
                     .Where(n => !n.StartsWith("Get", StringComparison.Ordinal) && n is not ("Confirm" or "Impersonate")))
        {
            Assert.Equal((directory, HttpStatusCode.Forbidden), (directory, (await viewer.PostAsync(directory, new { })).StatusCode));
            checkedRequests++;
            // However it is spelled.
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync(directory.ToUpperInvariant(), new { })).StatusCode);
        }

        Assert.InRange(checkedRequests, 30, 200);
        var editor = await SignedInAsync(app, "boss");
        Assert.True((await editor.CapabilitiesAsync()).GetProperty("canEdit").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await editor.PostAsync("CreateRole", new { name = "New" })).StatusCode);
    }

    [Fact]
    public async Task TheSettings_ApplyAtOnce_AndStay()
    {
        await using var app = await StartAsync();
        await UsersAsync(app);
        var settings = (await SettingsAsync(app)).GetProperty("settings");
        Assert.False(settings.GetProperty("allowRegistration").GetBoolean());
        Assert.Equal(8, settings.GetProperty("passwordLength").GetInt32());
        Assert.Equal(10, settings.GetProperty("reauthenticationMinutes").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/account/register")).StatusCode);

        await app.DoAsync("SaveLoginSettings", Settings(allowRegistration: true, passwordLength: 12, disabledProviders: ["Corp"]));

        Assert.Equal(HttpStatusCode.OK, (await app.Client.GetAsync("/account/register")).StatusCode);
        Assert.DoesNotContain("Corp Login", await app.Client.GetStringAsync("/account/login"));
        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsync("CreateUser", new { userName = "short", emailConfirmed = true, password = Password })).StatusCode);
        var changed = Assert.Single(await EventsAsync(app), e => e.Type == "settings.changed");
        Assert.Equal(["AllowRegistration", "DisabledProviders", "PasswordLength"], changed.Details!.Keys.Order());

        // Back to what the code says.
        await app.DoAsync("SaveLoginSettings", Settings());
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/account/register")).StatusCode);
        Assert.Contains("Corp Login", await app.Client.GetStringAsync("/account/login"));
    }

    [Theory]
    [InlineData(5, 5, 5, 10)]
    [InlineData(129, 5, 5, 10)]
    [InlineData(8, 0, 5, 10)]
    [InlineData(8, 5, 0, 10)]
    [InlineData(8, 5, 5, -1)]
    public async Task SettingsThatMakeNoSense_AreRejected(int password, int attempts, int lockout, int reauthentication)
    {
        await using var app = await StartAsync();

        var response = await app.PostAsync("SaveLoginSettings", Settings(
            passwordLength: password, maxFailedAttempts: attempts, lockoutMinutes: lockout, reauthenticationMinutes: reauthentication));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AConfirmedEmail_IsNotRequired_WhenNobodyCouldConfirmIt()
    {
        await using var app = await StartAsync(email: false);

        // No sender of confirmation links in this application.
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("SaveLoginSettings", Settings(requireConfirmedEmail: true))).StatusCode);
    }

    [Fact]
    public async Task TheSettings_CanBeLeftToTheCode()
    {
        await using var app = await StartAsync(loginSettings: false);

        Assert.Equal(HttpStatusCode.NotFound, (await app.PostAsync("GetLoginSettings")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.PostAsync("SaveLoginSettings", Settings(allowRegistration: true))).StatusCode);
    }

    private static object Settings(
        bool allowRegistration = false, bool requireConfirmedEmail = false, int passwordLength = 8, int maxFailedAttempts = 5,
        int lockoutMinutes = 5, int reauthenticationMinutes = 10, bool passkeys = true, string[]? disabledProviders = null) =>
        new
        {
            allowRegistration, requireConfirmedEmail, allowDeletion = false, passwordLength, maxFailedAttempts, lockoutMinutes,
            reauthenticationMinutes, passkeys, disabledProviders = disabledProviders ?? [],
        };

    private static Task<JsonElement> SettingsAsync(TestApp app) => app.PostAsync<JsonElement>("GetLoginSettings");

    private static async Task<Event[]> EventsAsync(TestApp app) =>
        (await app.PostAsync<EventPage>("GetEvents", new { page = 1, pageSize = 200 })).Items;

    private static async Task<(string Admin, string Alice)> UsersAsync(TestApp app)
    {
        var admin = await app.CreateUserAsync("admin", "admin@example.com", Password);
        await app.CreateRoleAsync("Admin");
        await app.DoAsync("SetUserRoles", new { id = admin, roles = new[] { "Admin" } });
        return (admin, await app.CreateUserAsync("alice", "alice@example.com", Password));
    }

    private static async Task<Browser> SignedInAsync(TestApp app, string name)
    {
        var browser = new Browser(app);
        await browser.GetAsync($"/sign-in?name={name}&password={Uri.EscapeDataString(Password)}");
        Assert.Equal(name, await browser.TextAsync("/who"));
        return browser;
    }

    private static Task<TestApp> StartAsync(
        bool sessions = true, string? editPermission = null, bool loginSettings = true, bool email = true,
        Action<Microsoft.AspNetCore.Routing.RouteGroupBuilder>? decide = null, Action<AuthWayBuilder>? configure = null) =>
        TestApp.StartAsync(
            decide: decide,
            services: s =>
            {
                s.AddIdentityCore<AppUser>().AddSignInManager();
                s.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
                s.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
                s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Corp", "Corp Login", null);
                if (!email)
                    return;
                s.AddSingleton<Mailbox>();
                s.AddSingleton<IEmailSender>(p => p.GetRequiredService<Mailbox>());
            },
            configure: x =>
            {
                if (sessions)
                    x.AddSessions();
                x.AddPermissions(new PermissionDefinition("orders.edit", "Orders"));
                x.AddPermissions(new PermissionDefinition("users.impersonate", "Users"), new PermissionDefinition("users.edit", "Users"));
                x.GrantAllPermissionsTo("Admin");
                x.Options.ImpersonationPermission = "users.impersonate";
                x.AddAccountPages();
                x.Services.AddSingleton(new PanelOptions { EditPermission = editPermission, LoginSettings = loginSettings });
                configure?.Invoke(x);
            },
            endpoints: app =>
            {
                app.MapAuthWayAccount();
                app.MapGet("/who", (HttpContext context) => context.User.Identity?.Name ?? "");
                app.MapGet("/actor", (HttpContext context) => context.GetImpersonation()?.ActorName ?? "");
                app.MapGet("/signed-in", async (HttpContext context) =>
                    (await context.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Properties is { } properties
                        ? Events.SignInTime.Of(properties)?.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""
                        : "");
                app.MapGet("/sign-in-earlier", async (
                    HttpContext context, string name, int minutes, SignInManager<AppUser> signIn, UserManager<AppUser> users) =>
                {
                    var principal = await signIn.CreateUserPrincipalAsync((await users.FindByNameAsync(name))!);
                    var time = DateTimeOffset.UtcNow.AddMinutes(-minutes).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
                    await context.SignInAsync(
                        IdentityConstants.ApplicationScheme, principal, new AuthenticationProperties { Items = { [Events.SignInTime.Key] = time } });
                });
                app.MapGet("/sign-in", async (string name, string? password, SignInManager<AppUser> signIn, UserManager<AppUser> users) =>
                {
                    if (password is not null)
                        await signIn.PasswordSignInAsync(name, password, false, false);
                    else
                        await signIn.SignInAsync((await users.FindByNameAsync(name))!, false);
                });
            });

    private sealed record EventPage(Event[] Items, int Total);

    private sealed record Event(string Type, string? UserId, string? ActorId, Dictionary<string, string?>? Details);

    private sealed class Mailbox : IEmailSender
    {
        public ConcurrentQueue<(string To, string Text)> Sent { get; } = new();

        public Task SendEmailAsync(string email, string subject, string htmlMessage)
        {
            Sent.Enqueue((email, htmlMessage));
            return Task.CompletedTask;
        }
    }

    private sealed class Browser(TestApp app)
    {
        public Dictionary<string, string> Cookies { get; private init; } = [];

        public Browser Copy() => new(app) { Cookies = new(Cookies) };

        public async Task ConfirmAsync() =>
            Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("Confirm", new { password = Password })).StatusCode);

        public async Task<JsonElement> CapabilitiesAsync() =>
            await (await PostAsync("GetCapabilities", new { })).Content.ReadFromJsonAsync<JsonElement>();

        public async Task<string> TextAsync(string url)
        {
            var response = await GetAsync(url);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : response.StatusCode.ToString();
        }

        public Task<HttpResponseMessage> GetAsync(string url) => SendAsync(new HttpRequestMessage(HttpMethod.Get, url));

        public Task<HttpResponseMessage> PostAsync(string request, object body) =>
            SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/auth/api/{request}") { Content = JsonContent.Create(body) });

        public Task<HttpResponseMessage> PostFormAsync(string url, Dictionary<string, string>? form = null, string? site = null)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form ?? []) };
            if (site is not null)
                message.Headers.Add("Sec-Fetch-Site", site);
            return SendAsync(message);
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message)
        {
            if (Cookies.Count > 0)
                message.Headers.Add("Cookie", string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}")));
            var response = await app.Client.SendAsync(message);
            if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
            {
                foreach (var cookie in cookies)
                {
                    var pair = cookie.Split(';')[0].Split('=', 2);
                    if (pair[1].Length == 0)
                        Cookies.Remove(pair[0]);
                    else
                        Cookies[pair[0]] = pair[1];
                }
            }
            return response;
        }
    }
}
