using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kododo.AuthWay.Account;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>The OpenID Connect server, as another application and an API see it.</summary>
public class ServerTests
{
    private const string Password = "Passw0rd!";
    private const string Secret = "a-secret-of-the-shop-32-characters";
    private const string Back = "https://shop.example.com/signin";

    [Fact]
    public async Task Discovery_SaysWhatIsSupported()
    {
        await using var app = await StartAsync();
        var json = await app.Client.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");

        Assert.Equal("http://localhost/", json.GetProperty("issuer").GetString());
        Assert.Equal(["S256"], Texts(json, "code_challenge_methods_supported"));
        Assert.Equal(["authorization_code", "client_credentials", "refresh_token"], Texts(json, "grant_types_supported").Order());
        var keys = await app.Client.GetFromJsonAsync<JsonElement>("/connect/keys");
        var key = Assert.Single(keys.GetProperty("keys").EnumerateArray());
        Assert.False(key.TryGetProperty("d", out _));
    }

    [Fact]
    public async Task User_SignsIn_AndTheApplicationGetsTokens()
    {
        await using var app = await StartAsync();
        var alice = await UserAsync(app);
        var browser = new Browser(app);

        // Not signed in: to the login page, and back to the same request.
        var response = await browser.GetAsync(Authorize("openid profile email roles orders offline_access"));
        var login = response.Headers.Location!;
        Assert.StartsWith("/account/login", login.IsAbsoluteUri ? login.PathAndQuery : login.OriginalString);
        response = await browser.SignInAsync(login);
        response = await browser.GetAsync(response.Headers.Location!.OriginalString);
        var query = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
        Assert.StartsWith(Back, response.Headers.Location.OriginalString);
        Assert.Equal("the-state", query["state"]);

        var tokens = await TokensAsync(app, query["code"]!);
        var access = Claims(tokens, "access_token");
        Assert.Equal(alice, access.GetProperty("sub").GetString());
        Assert.Equal("orders", access.GetProperty("aud").GetString());
        Assert.Equal("Seller", access.GetProperty("role").GetString());
        Assert.Equal("server", access.GetProperty("authway_permissions").GetString());
        Assert.False(access.TryGetProperty("permissions", out _));
        Assert.False(access.TryGetProperty("authway_stamp", out _));
        Assert.InRange(tokens.GetProperty("expires_in").GetInt32(), 200, 300);
        var id = Claims(tokens, "id_token");
        Assert.Equal("alice", id.GetProperty("name").GetString());
        Assert.True(id.TryGetProperty("auth_time", out _));
        Assert.False(id.TryGetProperty("authway_stamp", out _));

        var info = await (await GetAsync(app, "/connect/userinfo", tokens)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("alice@example.com", info.GetProperty("email").GetString());
    }

    [Fact]
    public async Task Scopes_LimitWhatIsTold()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var tokens = await SignedInAsync(app, "openid");

        var id = Claims(tokens, "id_token");
        Assert.False(id.TryGetProperty("email", out _));
        Assert.False(id.TryGetProperty("name", out _));
        Assert.False(Claims(tokens, "access_token").TryGetProperty("role", out _));
        Assert.False(tokens.TryGetProperty("refresh_token", out _));
        var info = await (await GetAsync(app, "/connect/userinfo", tokens)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(info.TryGetProperty("email", out _));
    }

    [Fact]
    public async Task ServerMode_ApiAsks_AndAChangeAppliesAtOnce()
    {
        await using var app = await StartAsync();
        var alice = await UserAsync(app);
        var tokens = await SignedInAsync(app, "openid orders");

        Assert.Equal(["orders.edit"], await PermissionsAsync(app, tokens));

        await app.DoAsync("SetUserRoles", new { id = alice, roles = Array.Empty<string>() });
        Assert.Empty(await PermissionsAsync(app, tokens));

        await app.DoAsync("LockUser", new { id = alice });
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(app, "/connect/permissions", tokens)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client.GetAsync("/connect/permissions")).StatusCode);
    }

    [Fact]
    public async Task TokenMode_PutsOnlyThePermissionsOfTheApi_IntoTheToken()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var tokens = await SignedInAsync(app, "openid stock");

        var access = Claims(tokens, "access_token");
        Assert.Equal("token", access.GetProperty("authway_permissions").GetString());
        Assert.Equal("stock.read", Assert.Single(Texts(access, "permissions")));
        Assert.InRange(tokens.GetProperty("expires_in").GetInt32(), 60, 120);
        Assert.False(Claims(tokens, "id_token").TryGetProperty("permissions", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(app, "/connect/permissions", tokens)).StatusCode);
    }

    [Fact]
    public async Task NoneMode_TellsNoPermissions()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var tokens = await SignedInAsync(app, "openid reports");

        var access = Claims(tokens, "access_token");
        Assert.Equal("none", access.GetProperty("authway_permissions").GetString());
        Assert.False(access.TryGetProperty("permissions", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(app, "/connect/permissions", tokens)).StatusCode);
    }

    [Fact]
    public async Task ATokenIsForOneApi()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);

        var response = await browser.GetAsync(Authorize("openid orders stock"));

        Assert.Contains("error=invalid_scope", response.Headers.Location!.Query);
    }

    [Fact]
    public async Task RefreshToken_WorksOnce_AndReadsTheUserAgain()
    {
        await using var app = await StartAsync();
        var alice = await UserAsync(app);
        var tokens = await SignedInAsync(app, "openid roles orders offline_access");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = Array.Empty<string>() });

        var fresh = await (await RefreshAsync(app, tokens)).Content.ReadFromJsonAsync<JsonElement>();

        Assert.False(Claims(fresh, "access_token").TryGetProperty("role", out _));
        Assert.NotEqual(tokens.GetProperty("refresh_token").GetString(), fresh.GetProperty("refresh_token").GetString());
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(app, fresh)).StatusCode);
    }

    [Fact]
    public async Task RefreshToken_EndsWithThePassword_AndWithALock()
    {
        await using var app = await StartAsync();
        var alice = await UserAsync(app);
        var tokens = await SignedInAsync(app, "openid offline_access");
        var others = await SignedInAsync(app, "openid offline_access");

        await app.DoAsync("LockUser", new { id = alice });
        Assert.Contains("invalid_grant", await (await RefreshAsync(app, tokens)).Content.ReadAsStringAsync());

        await app.DoAsync("UnlockUser", new { id = alice });
        await using (var scope = app.App.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = (await users.FindByIdAsync(alice))!;
            Assert.True((await users.ChangePasswordAsync(user, Password, "N3w-Passw0rd!")).Succeeded);
        }
        Assert.Contains("invalid_grant", await (await RefreshAsync(app, others)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RefreshToken_EndsWithItsSession_RevokedInThePanel()
    {
        await using var app = await StartAsync();
        var alice = await UserAsync(app);
        var tokens = await TokensOfAsync(app, await BrowserAsync(app), "openid offline_access");
        var session = (await app.PostAsync<JsonElement>("GetSessions", new { userId = alice }))[0].GetProperty("id").GetGuid();

        await app.DoAsync("RevokeSession", new { userId = alice, sessionId = session });

        Assert.Contains("invalid_grant", await (await RefreshAsync(app, tokens)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RefreshToken_EndsWithItsSession_WhenTheUserSignsOutThere()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var first = await BrowserAsync(app);
        var signedOut = await TokensOfAsync(app, first, "openid offline_access");
        var kept = await TokensOfAsync(app, await BrowserAsync(app), "openid offline_access");

        await first.PostAsync("/account/logout", []);

        Assert.Contains("invalid_grant", await (await RefreshAsync(app, signedOut)).Content.ReadAsStringAsync());
        var renewed = await (await RefreshAsync(app, kept)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(app, renewed)).StatusCode);
    }

    [Fact]
    public async Task Code_NeedsItsVerifierAndSecret_AndWorksOnce()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);

        async Task<string> CodeAsync() =>
            QueryHelpers.ParseQuery((await browser.GetAsync(Authorize("openid"))).Headers.Location!.Query)["code"]!;

        Assert.Equal(HttpStatusCode.BadRequest, (await RedeemAsync(app, await CodeAsync(), verifier: new string('x', 43))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RedeemAsync(app, await CodeAsync(), secret: "wrong")).StatusCode);
        var code = await CodeAsync();
        Assert.Equal(HttpStatusCode.OK, (await RedeemAsync(app, code)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await RedeemAsync(app, code)).StatusCode);
    }

    [Theory]
    [InlineData("code_challenge=", "x=")]
    [InlineData("code_challenge_method=S256", "code_challenge_method=plain")]
    [InlineData("signin", "evil")]
    [InlineData("client_id=shop", "client_id=unknown")]
    [InlineData("scope=openid", "scope=openid%20secret")]
    [InlineData("response_type=code", "response_type=token")]
    public async Task AWrongRequest_IsRefused(string right, string wrong)
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);

        var response = await browser.GetAsync(Authorize("openid").Replace(right, wrong));

        if (response.Headers.Location is { } location)
            Assert.Contains("error=", location.OriginalString);
        else
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task PromptNone_DoesNotShowTheLoginPage()
    {
        await using var app = await StartAsync();
        var response = await new Browser(app).GetAsync(Authorize("openid") + "&prompt=none");

        Assert.Contains("error=login_required", response.Headers.Location!.Query);
    }

    [Theory]
    [InlineData("&prompt=login")]
    [InlineData("&max_age=0")]
    public async Task User_HasToSignInAgain_WhenTheApplicationSaysSo(string parameter)
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);
        await Task.Delay(1100);

        var login = (await browser.GetAsync(Authorize("openid") + parameter)).Headers.Location!;
        Assert.Contains("/account/login", login.OriginalString);

        // Coming back without signing in is not enough.
        var again = QueryHelpers.ParseQuery(new Uri(new Uri("http://localhost"), login).Query)["ReturnUrl"].ToString();
        Assert.Contains("/account/login", (await browser.GetAsync(again)).Headers.Location!.OriginalString);

        login = (await browser.GetAsync(Authorize("openid") + parameter)).Headers.Location!;
        var back = (await browser.SignInAsync(login)).Headers.Location!;
        Assert.Contains("code=", (await browser.GetAsync(back.OriginalString)).Headers.Location!.Query);
    }

    [Fact]
    public async Task AnAdministratorAsAnotherUser_GetsNoTokens()
    {
        await using var app = await StartAsync();
        var alice = await UserAsync(app);
        var browser = new Browser(app);
        await browser.GetAsync($"/as?id={alice}");

        Assert.Contains("error=access_denied", (await browser.GetAsync(Authorize("openid"))).Headers.Location!.Query);
    }

    [Fact]
    public async Task AnApplication_CallsApisOnItsOwn_ButIsNoUser()
    {
        await using var app = await StartAsync();
        var response = await PostAsync(app, "/connect/token", new()
        {
            ["grant_type"] = "client_credentials", ["client_id"] = "robot", ["client_secret"] = Secret, ["scope"] = "orders",
        });
        var tokens = await response.Content.ReadFromJsonAsync<JsonElement>();

        var access = Claims(tokens, "access_token");
        Assert.Equal("client:robot", access.GetProperty("sub").GetString());
        Assert.Equal("orders", access.GetProperty("aud").GetString());
        // Without roles it has no permissions.
        Assert.Equal("server", access.GetProperty("authway_permissions").GetString());
        Assert.Empty(await PermissionsAsync(app, tokens));
        Assert.NotEqual(HttpStatusCode.OK, (await GetAsync(app, "/connect/userinfo", tokens)).StatusCode);

        response = await PostAsync(app, "/connect/token", new()
        {
            ["grant_type"] = "client_credentials", ["client_id"] = "shop", ["client_secret"] = Secret,
        });
        Assert.Contains("unauthorized_client", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AnApplicationWithRoles_HasTheirPermissions_AndAChangeAppliesAtOnce()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var tokens = await AppTokensAsync(app, "importer", Secret, "orders");

        Assert.Equal(["orders.edit"], await PermissionsAsync(app, tokens));

        var seller = (await app.PostAsync<JsonElement>("GetRoles")).EnumerateArray()
            .First(r => r.GetProperty("name").GetString() == "Seller").GetProperty("id").GetString();
        await app.DoAsync("SetRolePermission", new { roleId = seller, permission = "orders.edit", granted = false });
        Assert.Empty(await PermissionsAsync(app, tokens));

        await app.DoAsync("SetAppEnabled", new { id = await AppIdAsync(app, "importer"), enabled = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(app, "/connect/permissions", tokens)).StatusCode);
    }

    [Fact]
    public async Task AnApplicationWithRoles_InTokenMode_HasThePermissionsInTheToken()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var access = Claims(await AppTokensAsync(app, "importer", Secret, "stock"), "access_token");

        Assert.Equal("token", access.GetProperty("authway_permissions").GetString());
        Assert.Equal("stock.read", Assert.Single(Texts(access, "permissions")));
    }

    [Fact]
    public async Task RolesOfAnApplication_AreSetInThePanel_AndFollowTheRole()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        await app.CreateRoleAsync("Boss");
        var created = await app.PostAsync<JsonElement>("CreateApp", new { clientId = "job", name = "Job", kind = "machine" });
        var (id, secret) = (created.GetProperty("id").GetString()!, created.GetProperty("secret").GetString()!);
        await app.DoAsync("SaveApp", new { id, name = "Job", scopes = new[] { "orders" } });

        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsync("SetAppRoles", new { id, roles = new[] { "Boss" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsync("SetAppRoles", new { id, roles = new[] { "Nobody" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("SetAppRoles", new { id = await AppIdAsync(app, "shop"), roles = new[] { "Seller" } })).StatusCode);
        await app.DoAsync("SetAppRoles", new { id, roles = new[] { "Seller" } });
        var tokens = await AppTokensAsync(app, "job", secret, "orders");
        Assert.Equal(["orders.edit"], await PermissionsAsync(app, tokens));
        Assert.Equal(["Seller"], RolesOf(await app.PostAsync<JsonElement>("GetApps"), "job"));

        var seller = (await app.PostAsync<JsonElement>("GetRoles")).EnumerateArray()
            .First(r => r.GetProperty("name").GetString() == "Seller").GetProperty("id").GetString();
        await app.DoAsync("RenameRole", new { id = seller, name = "Clerk" });
        Assert.Equal(["Clerk"], RolesOf(await app.PostAsync<JsonElement>("GetApps"), "job"));
        Assert.Equal(["orders.edit"], await PermissionsAsync(app, tokens));
        await app.DoAsync("DeleteRole", new { id = seller });
        Assert.Empty(RolesOf(await app.PostAsync<JsonElement>("GetApps"), "job"));
        Assert.Empty(await PermissionsAsync(app, tokens));

        var events = (await app.PostAsync<JsonElement>("GetEvents", new { category = "app" })).GetProperty("items").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() == "app.roles_changed");
        Assert.Equal("Seller", Assert.Single(events).GetProperty("details").GetProperty("roles").GetString());

        static string[] RolesOf(JsonElement apps, string clientId) => [.. apps.EnumerateArray()
            .First(a => a.GetProperty("clientId").GetString() == clientId).GetProperty("roles").EnumerateArray().Select(r => r.GetString()!)];
    }

    [Fact]
    public async Task AnApplication_CannotHaveARoleWithAllPermissions_InTheCode()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var app = await TestApp.StartAsync(
                services: s =>
                {
                    s.AddIdentityCore<AppUser>().AddSignInManager();
                    s.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
                },
                configure: x =>
                {
                    x.GrantAllPermissionsTo("Boss");
                    x.AddServer(s =>
                    {
                        s.Issuer = "http://localhost";
                        s.AllowHttp = true;
                        s.AddApi("orders", a => a.Permissions = ["orders"]);
                        s.AddClient("robot", c =>
                        {
                            c.Secret = Secret;
                            c.Scopes = ["orders"];
                            c.AllowClientCredentials = true;
                            c.Roles = ["Boss"];
                        });
                    });
                },
                endpoints: app => app.MapAuthWayServer());
        });

        Assert.Contains("all permissions", error.ToString());
    }

    private static async Task<JsonElement> AppTokensAsync(TestApp app, string clientId, string secret, string scope)
    {
        var response = await PostAsync(app, "/connect/token", new()
        {
            ["grant_type"] = "client_credentials", ["client_id"] = clientId, ["client_secret"] = secret, ["scope"] = scope,
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task ARevokedToken_EndsAtOnceOnTheServer()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var tokens = await SignedInAsync(app, "openid orders");
        await PostAsync(app, "/connect/revoke", new()
        {
            ["client_id"] = "shop", ["client_secret"] = Secret, ["token"] = tokens.GetProperty("access_token").GetString()!,
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(app, "/connect/permissions", tokens)).StatusCode);
    }

    [Fact]
    public async Task SigningOut_WithTheTokenOfTheUser_IsAtOnce_AndOtherwiseAsks()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);
        var code = QueryHelpers.ParseQuery((await browser.GetAsync(Authorize("openid"))).Headers.Location!.Query)["code"];
        var hint = (await TokensAsync(app, code!)).GetProperty("id_token").GetString();
        var url = "/connect/endsession?post_logout_redirect_uri=https%3A%2F%2Fshop.example.com%2Fbye&client_id=shop";

        Assert.StartsWith("/account/logout", (await browser.GetAsync(url)).Headers.Location!.OriginalString);
        Assert.Equal("alice", await browser.TextAsync("/who"));

        var response = await browser.GetAsync(url + "&id_token_hint=" + hint);
        Assert.StartsWith("https://shop.example.com/bye", response.Headers.Location!.OriginalString);
        Assert.Equal("", await browser.TextAsync("/who"));
    }

    [Fact]
    public async Task Keys_AreProtected_PublishedBeforeTheyAreUsed_AndDeleted()
    {
        var time = new Clock();
        await using var app = await StartAsync(s => s.AddSingleton<TimeProvider>(time));
        var keys = app.App.Services.GetRequiredService<ServerKeys>();

        Assert.Equal(1, await CountAsync());
        await keys.RefreshAsync(default);
        Assert.Equal(1, await CountAsync());
        time.Now += TimeSpan.FromDays(89);
        await keys.RefreshAsync(default);
        Assert.Equal(2, await CountAsync());
        // Both are published.
        var json = await app.Client.GetFromJsonAsync<JsonElement>("/connect/keys");
        Assert.Equal(2, json.GetProperty("keys").GetArrayLength());
        time.Now += TimeSpan.FromDays(10);
        await keys.RefreshAsync(default);
        Assert.Equal(2, await CountAsync());
        time.Now += TimeSpan.FromDays(10);
        await keys.RefreshAsync(default);
        Assert.Equal(1, await CountAsync());

        await using var scope = app.App.Services.CreateAsyncScope();
        var key = await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Keys.FirstAsync();
        using var rsa = RSA.Create();
        Assert.ThrowsAny<CryptographicException>(() => rsa.ImportPkcs8PrivateKey(key.PrivateKey, out _));

        async Task<int> CountAsync()
        {
            await using var scope = app.App.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Keys.CountAsync(k => k.Use == "sign");
        }
    }

    [Fact]
    public async Task Tokens_StayValid_AfterTheKeyChanges()
    {
        var now = DateTimeOffset.UtcNow;
        var time = new Clock { Now = now.AddDays(-100) };
        await using var app = await StartAsync(s => s.AddSingleton<TimeProvider>(time));
        var keys = app.App.Services.GetRequiredService<ServerKeys>();
        time.Now = now;
        await UserAsync(app);
        var tokens = await SignedInAsync(app, "openid orders offline_access");

        // The next one was added in time, and is in use by now.
        time.Now = now.AddDays(-12);
        await keys.RefreshAsync(default);
        time.Now = now;
        await keys.RefreshAsync(default);

        Assert.Equal(["orders.edit"], await PermissionsAsync(app, tokens));
        var fresh = await (await RefreshAsync(app, tokens)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(Kid(tokens), Kid(fresh));
        Assert.Equal(["orders.edit"], await PermissionsAsync(app, fresh));

        static string? Kid(JsonElement tokens) => JsonDocument.Parse(WebEncoders.Base64UrlDecode(
            tokens.GetProperty("access_token").GetString()!.Split('.')[0])).RootElement.GetProperty("kid").GetString();
    }

    [Theory]
    [InlineData("http://shop.example.com/signin")]
    [InlineData("https://shop.example.com/*")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://shop.example.com/#x")]
    [InlineData("/signin")]
    public void ADangerousRedirectUri_IsRefused(string uri)
    {
        var options = new ServerOptions { Issuer = "https://login.example.com" };
        options.AddClient("shop", c => c.RedirectUris = [uri]);

        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    [Fact]
    public void WrongSettings_AreRefused()
    {
        Assert.Throws<InvalidOperationException>(new ServerOptions().Validate);
        Assert.Throws<InvalidOperationException>(new ServerOptions { Issuer = "http://login.example.com" }.Validate);
        var weak = new ServerOptions { Issuer = "https://login.example.com" }
            .AddClient("shop", c => { c.Secret = "short"; c.RedirectUris = [Back]; });
        Assert.Throws<InvalidOperationException>(weak.Validate);
        var twice = new ServerOptions { Issuer = "https://login.example.com" }.AddApi("orders").AddApi("other", a => a.Scopes = ["orders"]);
        Assert.Throws<InvalidOperationException>(twice.Validate);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerOptions { AccessTokenLifetime = TimeSpan.FromDays(2) });
    }

    private static Task<TestApp> StartAsync(Action<IServiceCollection>? services = null) => TestApp.StartAsync(
        services: s =>
        {
            s.AddIdentityCore<AppUser>().AddSignInManager();
            s.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
            s.AddSingleton(new LogoutHttp(new Shop()));
            services?.Invoke(s);
        },
        configure: x =>
        {
            x.AddPermissions(
                new PermissionDefinition("orders.edit", "Orders"), new PermissionDefinition("ordersecret", "Orders"),
                new PermissionDefinition("stock.read", "Stock"),
                new PermissionDefinition("users.impersonate", "Users"));
            x.Options.ImpersonationPermission = "users.impersonate";
            x.GrantAllPermissionsTo("Boss");
            x.AddSessions();
            x.AddAccountPages(o => o.AllowDeletion = true);
            x.AddServer(s =>
            {
                s.Issuer = "http://localhost";
                s.AllowHttp = true;
                s.AddApi("orders", a =>
                {
                    a.Permissions = ["orders"];
                    a.Descriptions["orders"] = "Reads your orders";
                });
                s.AddApi("stock", a =>
                {
                    a.Permissions = ["stock"];
                    a.PermissionMode = PermissionMode.Token;
                    a.AccessTokenLifetime = TimeSpan.FromMinutes(2);
                });
                s.AddApi("reports", a => a.PermissionMode = PermissionMode.None);
                s.AddClient("shop", c =>
                {
                    c.Secret = Secret;
                    c.RedirectUris = [Back];
                    c.PostLogoutRedirectUris = ["https://shop.example.com/bye"];
                    c.BackChannelLogoutUri = "https://shop.example.com/signout";
                    c.Scopes = ["profile", "email", "roles", "orders", "stock", "reports"];
                    c.AllowRefreshTokens = true;
                });
                s.AddClient("partner", c =>
                {
                    c.Name = "Partner <1>";
                    c.Secret = Secret;
                    c.RedirectUris = [Back];
                    c.Scopes = ["profile", "email", "orders"];
                    c.AllowRefreshTokens = true;
                    c.RequireConsent = true;
                });
                s.AddClient("old", c =>
                {
                    c.Secret = Secret;
                    c.RedirectUris = [Back];
                    c.RequirePkce = false;
                });
                s.AddClient("robot", c =>
                {
                    c.Secret = Secret;
                    c.Scopes = ["orders"];
                    c.AllowClientCredentials = true;
                });
                s.AddClient("importer", c =>
                {
                    c.Secret = Secret;
                    c.Scopes = ["orders", "stock"];
                    c.AllowClientCredentials = true;
                    c.Roles = ["Seller"];
                });
            });
        },
        endpoints: app =>
        {
            if (app.Services.GetService<Microsoft.AspNetCore.Cors.Infrastructure.ICorsService>() is not null)
                app.UseCors();
            app.MapAuthWayAccount();
            app.MapAuthWayServer();
            app.MapGet("/who", (HttpContext context) => context.User.Identity?.Name ?? "");
            app.MapGet("/impersonate", (string id, Identity.IImpersonator impersonator) => impersonator.StartAsync(id, "x", null, default));
            // The cookie of an administrator who acts as the user: here only the claims count.
            app.MapGet("/as", async (string id, HttpContext context, SignInManager<AppUser> signIn, UserManager<AppUser> users) =>
            {
                var principal = await signIn.CreateUserPrincipalAsync((await users.FindByIdAsync(id))!);
                var identity = (System.Security.Claims.ClaimsIdentity)principal.Identity!;
                identity.AddClaim(new("authway:actor_id", "1"));
                identity.AddClaim(new("authway:impersonation_ends", DateTimeOffset.UtcNow.AddMinutes(9).ToUnixTimeSeconds().ToString()));
                await context.SignInAsync(IdentityConstants.ApplicationScheme, principal);
            });
        });

    [Fact]
    public async Task Consent_IsAskedOnce_AndAgainForMore()
    {
        await using var app = await StartAsync();
        var alice = await UserAsync(app);
        var browser = await BrowserAsync(app);

        var ask = (await browser.GetAsync(Partner("openid email orders"))).Headers.Location!.OriginalString;
        Assert.StartsWith("/account/consent?ticket=", ask);
        var page = await browser.TextAsync(ask);
        Assert.Contains("Partner &lt;1&gt; wants to use your account", page);
        Assert.Contains("shop.example.com asks for access.", page);
        Assert.Contains("Knows your email: alice@example.com", page);
        Assert.Contains("Reads your orders", page);
        // Nothing yet: only the button counts.
        Assert.StartsWith("/account/consent", (await browser.GetAsync(Partner("openid email orders"))).Headers.Location!.OriginalString);

        var back = (await browser.PostAsync(ask, new() { ["allow"] = "true" })).Headers.Location!.OriginalString;
        Assert.Contains("code=", (await browser.GetAsync(back)).Headers.Location!.Query);
        Assert.Contains("code=", (await browser.GetAsync(Partner("openid email orders"))).Headers.Location!.Query);
        Assert.Contains("code=", (await browser.GetAsync(Partner("openid email"))).Headers.Location!.Query);
        Assert.StartsWith("/account/consent", (await browser.GetAsync(Partner("openid profile email"))).Headers.Location!.OriginalString);
        Assert.Contains("error=consent_required", (await browser.GetAsync(Partner("openid profile") + "&prompt=none")).Headers.Location!.Query);

        var events = (await app.PostAsync<JsonElement>("GetEvents", new { userId = alice, page = 1, pageSize = 50 })).GetProperty("items");
        Assert.Contains(events.EnumerateArray(), e => e.GetProperty("type").GetString() == "app.allowed");
    }

    [Fact]
    public async Task Consent_CanBeRefused()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);
        var ask = (await browser.GetAsync(Partner("openid email"))).Headers.Location!.OriginalString;

        var back = (await browser.PostAsync(ask, new() { ["allow"] = "false" })).Headers.Location!.OriginalString;

        Assert.Contains("error=access_denied", (await browser.GetAsync(back)).Headers.Location!.Query);
        Assert.StartsWith("/account/consent", (await browser.GetAsync(Partner("openid email"))).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Consent_IsAskedAgain_WhenTheApplicationSaysSo()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);

        // Also a trusted one.
        var ask = (await browser.GetAsync(Authorize("openid") + "&prompt=consent")).Headers.Location!.OriginalString;
        Assert.StartsWith("/account/consent", ask);
        var back = (await browser.PostAsync(ask, new() { ["allow"] = "true" })).Headers.Location!.OriginalString;
        Assert.Contains("code=", (await browser.GetAsync(back)).Headers.Location!.Query);
        Assert.StartsWith("/account/consent", (await browser.GetAsync(Authorize("openid") + "&prompt=consent")).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Consent_IsForTheUserWhoWasAsked()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        await app.CreateUserAsync("bob", "bob@example.com", Password);
        var ask = (await (await BrowserAsync(app)).GetAsync(Partner("openid email"))).Headers.Location!.OriginalString;
        var bob = new Browser(app);
        await bob.SignInAsync(new Uri("/account/login", UriKind.Relative), "bob");

        Assert.StartsWith("/connect/authorize", (await bob.GetAsync(ask)).Headers.Location!.OriginalString);
        Assert.Contains("no longer valid", await bob.TextAsync("/account/consent?ticket=abc"));
        Assert.Contains("no longer valid", await bob.TextAsync("/account/consent"));
        Assert.Contains("/account/login", (await new Browser(app).GetAsync(ask)).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task User_SeesTheApplications_AndTakesTheAccessBack()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);
        Assert.Contains("No application has access", await browser.TextAsync("/account/apps"));
        var ask = (await browser.GetAsync(Partner("openid email orders offline_access"))).Headers.Location!.OriginalString;
        var back = (await browser.PostAsync(ask, new() { ["allow"] = "true" })).Headers.Location!.OriginalString;
        var code = QueryHelpers.ParseQuery((await browser.GetAsync(back)).Headers.Location!.Query)["code"].ToString();
        var tokens = JsonDocument.Parse(await (await RedeemAsync(app, code, client: "partner")).Content.ReadAsStringAsync()).RootElement;
        var shop = await SignedInAsync(app, "openid orders offline_access");
        // A code that is not used yet ends too.
        var pending = QueryHelpers.ParseQuery((await browser.GetAsync(Partner("openid email"))).Headers.Location!.Query)["code"].ToString();

        var page = await browser.TextAsync("/account/apps");
        Assert.Contains("Partner &lt;1&gt;", page);
        Assert.Contains("Knows your email", page);
        Assert.Contains("shop", page);
        Assert.Contains("Partner &lt;1&gt;, shop", await browser.TextAsync("/account"));
        var id = Regex.Match(page, "Partner[\\s\\S]*?action=\"([^\"]+)\"").Groups[1].Value;
        await browser.PostAsync("/account/apps", new(), WebUtility.HtmlDecode(id));

        Assert.DoesNotContain("Partner", await browser.TextAsync("/account/apps"));
        Assert.Contains("invalid_grant", await (await RefreshAsync(app, tokens, "partner")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(app, "/connect/permissions", tokens)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await RedeemAsync(app, pending, client: "partner")).StatusCode);
        Assert.StartsWith("/account/consent", (await browser.GetAsync(Partner("openid email"))).Headers.Location!.OriginalString);
        // The other application is not touched.
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(app, shop)).StatusCode);
    }

    [Fact]
    public async Task NobodyTakesBackTheAccessOfAnotherUser()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        await app.CreateUserAsync("bob", "bob@example.com", Password);
        var shop = await SignedInAsync(app, "openid offline_access");
        var page = await (await BrowserAsync(app)).TextAsync("/account/apps");
        var url = WebUtility.HtmlDecode(Regex.Match(page, "action=\"(/account/apps[^\"]+)\"").Groups[1].Value);
        var bob = new Browser(app);
        await bob.SignInAsync(new Uri("/account/login", UriKind.Relative), "bob");

        await bob.PostAsync("/account", new(), url);

        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(app, shop)).StatusCode);
    }

    [Fact]
    public async Task ADeletedUser_LeavesNothing()
    {
        await using var app = await StartAsync();
        var alice = await UserAsync(app);
        await SignedInAsync(app, "openid offline_access");
        await app.DoAsync("DeleteUser", new { id = alice });

        await using var scope = app.App.Services.CreateAsyncScope();
        var tokens = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictTokenManager>();
        Assert.Empty(await tokens.FindBySubjectAsync(alice).ToListAsync());
    }

    [Fact]
    public async Task Panel_AddsAnApplication_WithSecretsThatCanBeReplaced()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var created = await app.PostAsync<JsonElement>("CreateApp", new { clientId = "stockroom", name = "Stockroom", kind = "web", redirectUri = Back });
        var (id, first) = (created.GetProperty("id").GetString()!, created.GetProperty("secret").GetString()!);
        var url = Authorize("openid email").Replace("client_id=shop", "client_id=stockroom");

        // With consent by default.
        var browser = await BrowserAsync(app);
        var ask = (await browser.GetAsync(url)).Headers.Location!.OriginalString;
        Assert.StartsWith("/account/consent", ask);
        await browser.PostAsync(ask, new() { ["allow"] = "true" });
        await SaveAsync(["email", "orders"], refresh: true);
        var second = (await app.PostAsync<JsonElement>("CreateAppSecret", new { id, months = 3 })).GetProperty("secret").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await RedeemAsync(app, await CodeAsync(), secret: first, client: "stockroom")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RedeemAsync(app, await CodeAsync(), secret: second, client: "stockroom")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await RedeemAsync(app, await CodeAsync(), secret: "not-the-secret-of-this-application", client: "stockroom")).StatusCode);

        var details = await app.PostAsync<JsonElement>("GetApp", new { id });
        Assert.DoesNotContain(first, details.GetRawText());
        Assert.Equal(1, details.GetProperty("app").GetProperty("people").GetInt32());
        var old = details.GetProperty("secrets")[1].GetProperty("id").GetString();
        await app.DoAsync("DeleteAppSecret", new { id, secretId = old });
        Assert.NotEqual(HttpStatusCode.OK, (await RedeemAsync(app, await CodeAsync(), secret: first, client: "stockroom")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RedeemAsync(app, await CodeAsync(), secret: second, client: "stockroom")).StatusCode);

        var users = await app.PostAsync<JsonElement>("GetAppUsers", new { id, page = 1, pageSize = 25 });
        Assert.Equal("alice", users.GetProperty("items")[0].GetProperty("name").GetString());
        await app.DoAsync("DeleteApp", new { id });
        Assert.StartsWith("/account/request-error", (await browser.GetAsync(url)).Headers.Location!.OriginalString);

        async Task<string> CodeAsync() => QueryHelpers.ParseQuery((await browser.GetAsync(url)).Headers.Location!.Query)["code"].ToString();

        Task SaveAsync(string[] scopes, bool refresh) => app.DoAsync("SaveApp", new
        {
            id, name = "Stockroom", redirectUris = new[] { Back }, postLogoutRedirectUris = Array.Empty<string>(), scopes,
            allowRefreshTokens = refresh, requireConsent = true,
        });
    }

    [Fact]
    public async Task Panel_AnExpiredSecret_IsRefused()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        await using var scope = app.App.Services.CreateAsyncScope();
        var apps = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>();
        var created = await app.PostAsync<JsonElement>("CreateApp", new { clientId = "job", name = "Job", kind = "machine" });
        var secret = created.GetProperty("secret").GetString()!;
        var entity = (await apps.FindByClientIdAsync("job"))!;
        Assert.True(await apps.ValidateClientSecretAsync(entity, secret));
        var descriptor = new OpenIddict.Abstractions.OpenIddictApplicationDescriptor();
        await apps.PopulateAsync(descriptor, entity);
        ServerApps.Write(descriptor.Properties, ServerApps.Read(descriptor.Properties).Select(s => s with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) }));
        await apps.UpdateAsync(entity, descriptor);

        Assert.False(await apps.ValidateClientSecretAsync(entity, secret));
    }

    [Fact]
    public async Task Panel_TurnsAnApplicationOff_AlsoOneFromTheCode()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var tokens = await SignedInAsync(app, "openid orders offline_access");
        var shop = await AppIdAsync(app, "shop");

        await app.DoAsync("SetAppEnabled", new { id = shop, enabled = false });
        Assert.NotEqual(HttpStatusCode.OK, (await RefreshAsync(app, tokens)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(app, "/connect/permissions", tokens)).StatusCode);
        var browser = await BrowserAsync(app);
        Assert.DoesNotContain("code=", (await browser.GetAsync(Authorize("openid"))).Headers.Location?.OriginalString ?? "");

        await app.DoAsync("SetAppEnabled", new { id = shop, enabled = true });
        Assert.Contains("code=", (await browser.GetAsync(Authorize("openid"))).Headers.Location!.Query);

        // The rest is changed in the code.
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("DeleteApp", new { id = shop })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("CreateAppSecret", new { id = shop, months = 3 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("SaveApp", new { id = shop, name = "x" })).StatusCode);
    }

    [Fact]
    public async Task ClientsNoLongerInTheCode_AreDeletedOnlyAfterADay()
    {
        var time = new Clock();
        await using var app = await StartAsync(s => s.AddSingleton<TimeProvider>(time));
        var start = app.App.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<ServerStart>().Single();
        var newer = new OpenIddict.Abstractions.OpenIddictApplicationDescriptor { ClientId = "newer", ClientType = "public" };
        newer.Properties[ServerApps.FromCode] = JsonSerializer.SerializeToElement(true);
        await using (var scope = app.App.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>().CreateAsync(newer);

        // As an instance of an older version that does not know it yet.
        await start.RemoveOldClientsAsync(default);
        Assert.True(await ExistsAsync());
        time.Now += TimeSpan.FromHours(23);
        await start.RemoveOldClientsAsync(default);
        Assert.True(await ExistsAsync());
        time.Now += TimeSpan.FromHours(2);
        await start.RemoveOldClientsAsync(default);
        Assert.False(await ExistsAsync());
        Assert.NotNull(await AppIdAsync(app, "shop"));

        async Task<bool> ExistsAsync()
        {
            await using var scope = app.App.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>()
                .FindByClientIdAsync("newer") is not null;
        }
    }

    [Fact]
    public async Task OldClients_ThatCannotBeChecked_DoNotStopTheServer()
    {
        await using var app = await StartAsync();
        var start = app.App.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<ServerStart>().Single();
        var broken = new OpenIddict.Abstractions.OpenIddictApplicationDescriptor { ClientId = "broken", ClientType = "public" };
        broken.Properties[ServerApps.FromCode] = JsonSerializer.SerializeToElement(true);
        await using (var scope = app.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>().CreateAsync(broken);
            await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>()
                .Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreApplication<Guid>>()
                .Where(a => a.ClientId == "broken")
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.Properties, "{"));
        }

        await Assert.ThrowsAnyAsync<Exception>(() => start.RemoveOldClientsAsync(default));
        await start.SaveClientsAsync(default);
    }

    [Fact]
    public async Task AnApiOfTheCode_WithTheNameOfAnApplicationOfThePanel_StopsTheServer()
    {
        await using var app = await StartAsync();
        var start = app.App.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<ServerStart>().Single();
        await start.CheckApisAsync(default);
        await using (var scope = app.App.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>()
                .CreateAsync(new OpenIddict.Abstractions.OpenIddictApplicationDescriptor { ClientId = "Stock", ClientType = "public" });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => start.CheckApisAsync(default));
        Assert.Contains("The API stock has the name of the application Stock", error.Message);
    }

    [Fact]
    public async Task Panel_AddsAnApi_AndApplicationsUseIt()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        await app.DoAsync("SaveApi", Api("token"));
        Assert.Contains("parcels.read", Texts(await app.Client.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration"), "scopes_supported"));
        var created = await app.PostAsync<JsonElement>("CreateApp", new { clientId = "spa", name = "Spa", kind = "public", redirectUri = Back });
        var id = created.GetProperty("id").GetString()!;
        Assert.Equal(JsonValueKind.Null, created.GetProperty("secret").ValueKind);
        await SaveAsync("parcels.read");
        var browser = await BrowserAsync(app);
        var url = Authorize("openid parcels.read offline_access").Replace("client_id=shop", "client_id=spa");
        var code = QueryHelpers.ParseQuery((await browser.GetAsync(url)).Headers.Location!.Query)["code"].ToString();
        var response = await RedeemAsync(app, code, secret: "", client: "spa");
        var tokens = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var access = Claims(tokens, "access_token");
        Assert.Equal("parcels", access.GetProperty("aud").GetString());
        Assert.Equal("orders.edit", access.GetProperty("permissions").GetString());
        Assert.InRange(tokens.GetProperty("expires_in").GetInt32(), 400, 420);

        // Used, so it stays.
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("DeleteApi", new { name = "parcels" })).StatusCode);

        // A scope that is taken away does not come back with a refresh.
        await SaveAsync();
        var refreshed = JsonDocument.Parse(await (await RefreshAsync(app, tokens, "spa", "")).Content.ReadAsStringAsync()).RootElement;
        Assert.False(Claims(refreshed, "access_token").TryGetProperty("aud", out _));
        await app.DoAsync("DeleteApi", new { name = "parcels" });
        Assert.DoesNotContain("parcels.read", Texts(await app.Client.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration"), "scopes_supported"));

        Task SaveAsync(params string[] scopes) => app.DoAsync("SaveApp", new
        {
            id, name = "Spa", redirectUris = new[] { Back }, postLogoutRedirectUris = Array.Empty<string>(), scopes,
            allowRefreshTokens = true, requireConsent = false,
        });

        static object Api(string mode) => new
        {
            name = "parcels", isNew = true, title = "Parcels", scopes = new[] { new { name = "parcels.read", description = "Reads parcels" } },
            permissions = new[] { "orders" }, mode, accessTokenMinutes = 7,
        };
    }

    [Fact]
    public async Task Panel_ChangesTheModeOfAnApiFromTheCode()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        await app.DoAsync("SaveApi", new { name = "orders", isNew = false, mode = "token" });
        Assert.Equal("orders.edit", Claims(await SignedInAsync(app, "openid orders"), "access_token").GetProperty("permissions").GetString());
        await app.DoAsync("SaveApi", new { name = "orders", isNew = false, mode = (string?)null });
        Assert.Equal("server", Claims(await SignedInAsync(app, "openid orders"), "access_token").GetProperty("authway_permissions").GetString());
    }

    [Theory]
    [InlineData("shop", "web", "https://a.example.com/x")]
    [InlineData("SHOP", "web", "https://a.example.com/x")]
    [InlineData("a b", "web", "https://a.example.com/x")]
    [InlineData("new", "web", "javascript:alert(1)")]
    [InlineData("new", "web", "https://*.example.com/x")]
    [InlineData("new", "web", "https://a.example.com/x#y")]
    [InlineData("new", "web", "")]
    [InlineData("new", "other", "https://a.example.com/x")]
    public async Task Panel_RefusesABadApplication(string clientId, string kind, string redirectUri)
    {
        await using var app = await StartAsync();
        var response = await app.PostAsync("CreateApp", new { clientId, name = "New", kind, redirectUri });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("orders", "new.scope")]
    [InlineData("new", "orders")]
    [InlineData("new", "email")]
    [InlineData("new", "openid")]
    [InlineData("new", "a b")]
    public async Task Panel_RefusesABadApi(string name, string scope)
    {
        await using var app = await StartAsync();
        var response = await app.PostAsync("SaveApi", new { name, isNew = true, scopes = new[] { new { name = scope } } });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Panel_CreatesAKey_ThatWaitsFirst()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        await app.DoAsync("CreateKey", new { });
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("CreateKey")).StatusCode);

        var keys = (await app.PostAsync<JsonElement>("GetKeys")).GetProperty("keys").EnumerateArray().ToList();
        Assert.Equal(["next", "used"], keys.Select(k => k.GetProperty("state").GetString()));
        Assert.Equal(2, (await app.Client.GetFromJsonAsync<JsonElement>("/connect/keys")).GetProperty("keys").GetArrayLength());
        await SignedInAsync(app, "openid orders");
    }

    [Fact]
    public async Task Panel_RevokesFromOneUser_AndFromAll()
    {
        await using var app = await StartAsync();
        var alice = await UserAsync(app);
        var shop = await AppIdAsync(app, "shop");
        var tokens = await SignedInAsync(app, "openid offline_access");
        await app.DoAsync("RevokeAppUser", new { id = shop, userId = alice });
        Assert.NotEqual(HttpStatusCode.OK, (await RefreshAsync(app, tokens)).StatusCode);
        tokens = await SignedInAsync(app, "openid offline_access");
        await app.DoAsync("RevokeAppUsers", new { id = shop });
        Assert.NotEqual(HttpStatusCode.OK, (await RefreshAsync(app, tokens)).StatusCode);
        Assert.Equal(0, (await app.PostAsync<JsonElement>("GetAppUsers", new { id = shop, page = 1, pageSize = 25 })).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Panel_WithoutTheServer_HasNoApplications()
    {
        await using var app = await TestApp.StartAsync();
        Assert.False((await app.PostAsync<JsonElement>("GetCapabilities")).GetProperty("applications").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await app.PostAsync("GetApps")).StatusCode);
    }

    private static async Task<string> AppIdAsync(TestApp app, string clientId) =>
        (await app.PostAsync<JsonElement>("GetApps")).EnumerateArray()
            .First(a => a.GetProperty("clientId").GetString() == clientId).GetProperty("id").GetString()!;

    private static string Partner(string scope) => Authorize(scope).Replace("client_id=shop", "client_id=partner");

    private static async Task<string> UserAsync(TestApp app)
    {
        var role = await app.CreateRoleAsync("Seller");
        foreach (var permission in new[] { "orders.edit", "ordersecret", "stock.read" })
            await app.DoAsync("SetRolePermission", new { roleId = role, permission, granted = true });
        var id = await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.DoAsync("SetUserRoles", new { id, roles = new[] { "Seller" } });
        return id;
    }

    private static readonly string Verifier = new('v', 64);

    private static string Authorize(string scope) =>
        "/connect/authorize?client_id=shop&response_type=code&redirect_uri=" + Uri.EscapeDataString(Back)
        + "&scope=" + Uri.EscapeDataString(scope) + "&state=the-state&nonce=n&code_challenge_method=S256&code_challenge="
        + WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

    private static async Task<Browser> BrowserAsync(TestApp app)
    {
        var browser = new Browser(app);
        await browser.SignInAsync(new Uri("/account/login", UriKind.Relative));
        Assert.Equal("alice", await browser.TextAsync("/who"));
        return browser;
    }

    private static async Task<JsonElement> TokensOfAsync(TestApp app, Browser browser, string scope)
    {
        var response = await browser.GetAsync(Authorize(scope));
        return await TokensAsync(app, QueryHelpers.ParseQuery(response.Headers.Location!.Query)["code"]!);
    }

    private static async Task<JsonElement> SignedInAsync(TestApp app, string scope)
    {
        var response = await (await BrowserAsync(app)).GetAsync(Authorize(scope));
        return await TokensAsync(app, QueryHelpers.ParseQuery(response.Headers.Location!.Query)["code"]!);
    }

    private static async Task<JsonElement> TokensAsync(TestApp app, string code)
    {
        var response = await RedeemAsync(app, code);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement;
    }

    private static Task<HttpResponseMessage> RedeemAsync(TestApp app, string code, string? verifier = null, string secret = Secret, string client = "shop") =>
        PostAsync(app, "/connect/token", new()
        {
            ["grant_type"] = "authorization_code", ["client_id"] = client, ["client_secret"] = secret, ["code"] = code,
            ["redirect_uri"] = Back, ["code_verifier"] = verifier ?? Verifier,
        });

    private static Task<HttpResponseMessage> RefreshAsync(TestApp app, JsonElement tokens, string client = "shop", string secret = Secret) => PostAsync(app, "/connect/token", new()
    {
        ["grant_type"] = "refresh_token", ["client_id"] = client, ["client_secret"] = secret,
        ["refresh_token"] = tokens.GetProperty("refresh_token").GetString()!,
    });

    private static Task<HttpResponseMessage> PostAsync(TestApp app, string url, Dictionary<string, string> form) =>
        app.Client.PostAsync(url, new FormUrlEncodedContent(form.Where(f => f.Value.Length > 0)));

    private static Task<HttpResponseMessage> GetAsync(TestApp app, string url, JsonElement tokens) =>
        app.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, url)
        {
            Headers = { Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString()) },
        });

    private static async Task<string[]> PermissionsAsync(TestApp app, JsonElement tokens)
    {
        var response = await GetAsync(app, "/connect/permissions", tokens);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. Texts(await response.Content.ReadFromJsonAsync<JsonElement>(), "permissions")];
    }

    private static JsonElement Claims(JsonElement tokens, string token) => JsonDocument.Parse(
        WebEncoders.Base64UrlDecode(tokens.GetProperty(token).GetString()!.Split('.')[1])).RootElement;

    private static IEnumerable<string> Texts(JsonElement json, string name) => json.GetProperty(name) is { ValueKind: JsonValueKind.Array } many
        ? many.EnumerateArray().Select(e => e.GetString()!)
        : [json.GetProperty(name).GetString()!];

    /// <summary>What other applications are told.</summary>
    private sealed class Shop : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string Uri, string Token)> _got = new();

        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;

        public int Count => _got.Count;

        public async Task<(string Uri, string Token)> NextAsync()
        {
            for (var i = 0; i < 200; i++, await Task.Delay(50))
                if (_got.TryDequeue(out var message))
                    return message;
            throw new TimeoutException("Nobody was told.");
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
            _got.Enqueue((request.RequestUri!.AbsoluteUri, form["logout_token"].ToString()));
            return new HttpResponseMessage(Answer);
        }
    }

    private static JsonElement Payload(string token) =>
        JsonDocument.Parse(WebEncoders.Base64UrlDecode(token.Split('.')[1])).RootElement;

    private static async Task<string> SidAsync(TestApp app, Browser browser)
    {
        var response = await browser.GetAsync(Authorize("openid"));
        var tokens = await TokensAsync(app, QueryHelpers.ParseQuery(response.Headers.Location!.Query)["code"]!);
        Assert.False(Claims(tokens, "access_token").TryGetProperty("sid", out _));
        return Claims(tokens, "id_token").GetProperty("sid").GetString()!;
    }

    private static Task<TestApp> StartAsync(Shop shop, TimeProvider? time = null) => StartAsync(s =>
    {
        s.AddSingleton(new LogoutHttp(shop));
        if (time is not null)
            s.AddSingleton(time);
    });

    [Fact]
    public async Task Logout_TellsTheApplication_WithASignedMessage()
    {
        var shop = new Shop();
        await using var app = await StartAsync(shop);
        var alice = await UserAsync(app);
        var metadata = await app.Client.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");
        Assert.True(metadata.GetProperty("backchannel_logout_supported").GetBoolean());
        Assert.True(metadata.GetProperty("backchannel_logout_session_supported").GetBoolean());
        var browser = await BrowserAsync(app);
        var sid = await SidAsync(app, browser);
        Assert.Equal(sid, await SidAsync(app, browser));
        var other = await SidAsync(app, await BrowserAsync(app));
        Assert.NotEqual(sid, other);

        await browser.PostAsync("/account/logout", []);
        var (uri, token) = await shop.NextAsync();

        Assert.Equal("https://shop.example.com/signout", uri);
        var keys = new Microsoft.IdentityModel.Tokens.JsonWebKeySet(await app.Client.GetStringAsync("/connect/keys"));
        var result = await new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().ValidateTokenAsync(token, new()
        {
            ValidIssuer = "http://localhost/", ValidAudience = "shop", IssuerSigningKeys = keys.GetSigningKeys(), ValidTypes = ["logout+jwt"],
        });
        Assert.True(result.IsValid, result.Exception?.Message);
        var payload = Payload(token);
        Assert.Equal(alice, payload.GetProperty("sub").GetString());
        Assert.Equal(sid, payload.GetProperty("sid").GetString());
        Assert.Equal(JsonValueKind.Object, payload.GetProperty("events").GetProperty("http://schemas.openid.net/event/backchannel-logout").ValueKind);
        Assert.True(payload.TryGetProperty("jti", out _));
        Assert.False(payload.TryGetProperty("nonce", out _));
        await Task.Delay(300);
        Assert.Equal(0, shop.Count);
    }

    [Theory]
    [InlineData("SignOutEverywhere")]
    [InlineData("LockUser")]
    [InlineData("DeleteUser")]
    [InlineData("RevokeSession")]
    [InlineData("SetAppEnabled")]
    [InlineData("RevokeAppUser")]
    [InlineData("RevokeAppUsers")]
    public async Task Logout_IsToldWhatTheAdministratorEnds(string what)
    {
        var shop = new Shop();
        await using var app = await StartAsync(shop);
        var alice = await UserAsync(app);
        var sid = await SidAsync(app, await BrowserAsync(app));
        var id = await AppIdAsync(app, "shop");
        await app.DoAsync(what, what switch
        {
            "RevokeSession" => new
            {
                userId = alice,
                sessionId = (await app.PostAsync<JsonElement>("GetSessions", new { userId = alice }))[0].GetProperty("id").GetGuid(),
            },
            "SetAppEnabled" => new { id, enabled = false },
            "RevokeAppUser" => new { id, userId = alice },
            "RevokeAppUsers" => new { id },
            _ => (object)new { id = alice },
        });

        Assert.Equal(sid, Payload((await shop.NextAsync()).Token).GetProperty("sid").GetString());
    }

    [Fact]
    public async Task Logout_OfTheOtherSessions_KeepsThisOne()
    {
        var shop = new Shop();
        await using var app = await StartAsync(shop);
        var alice = await UserAsync(app);
        var browser = await BrowserAsync(app);
        var sid = await SidAsync(app, browser);
        var other = await SidAsync(app, await BrowserAsync(app));

        await browser.PostAsync("/account/password", new() { ["CurrentPassword"] = Password, ["Password"] = "Passw0rd!2", ["Repeated"] = "Passw0rd!2" });

        Assert.Equal(other, Payload((await shop.NextAsync()).Token).GetProperty("sid").GetString());
        Assert.Equal(sid, await SidAsync(app, browser));
        Assert.Equal(0, shop.Count);
    }

    [Fact]
    public async Task Logout_OfTheAdministrator_WaitsUntilTheyAreBack()
    {
        var shop = new Shop();
        await using var app = await StartAsync(shop);
        await UserAsync(app);
        await app.DoAsync("SetRolePermission", new
        {
            roleId = (await app.PostAsync<JsonElement>("GetRoles"))[0].GetProperty("id").GetString(), permission = "users.impersonate", granted = true,
        });
        var bob = await app.CreateUserAsync("bob", "bob@example.com", Password);
        var browser = await BrowserAsync(app);
        var sid = await SidAsync(app, browser);

        await browser.GetAsync("/impersonate?id=" + bob);
        Assert.Equal("bob", await browser.TextAsync("/who"));
        await browser.PostAsync("/account/manage", [], "/account/impersonation/end");
        Assert.Equal("alice", await browser.TextAsync("/who"));
        Assert.Equal(sid, await SidAsync(app, browser));
        Assert.Equal(0, shop.Count);

        // Signing out in the middle ends the administrator's, too.
        await browser.GetAsync("/impersonate?id=" + bob);
        await browser.PostAsync("/account/logout", []);
        Assert.Equal(sid, Payload((await shop.NextAsync()).Token).GetProperty("sid").GetString());
    }

    [Fact]
    public async Task Logout_IsTriedAgain_AndThenGivenUp()
    {
        var shop = new Shop { Answer = HttpStatusCode.InternalServerError };
        var time = new Clock();
        await using var app = await StartAsync(shop, time);
        await UserAsync(app);
        var browser = await BrowserAsync(app);
        await SidAsync(app, browser);
        await browser.PostAsync("/account/logout", []);
        var logout = app.App.Services.GetRequiredService<ServerLogout>();
        await shop.NextAsync();
        foreach (var wait in ServerLogout.Waits[..^1])
        {
            Assert.Equal(0, await logout.SendDueAsync(default));
            time.Now += wait + TimeSpan.FromSeconds(1);
            await logout.SendDueAsync(default);
            await shop.NextAsync();
        }

        for (var i = 0; i < 100 && await CountAsync() > 0; i++)
            await Task.Delay(50);
        Assert.Equal(0, await CountAsync());
        var events = (await app.PostAsync<JsonElement>("GetEvents", new { page = 1, pageSize = 50 })).GetProperty("items");
        Assert.Contains(events.EnumerateArray(), e => e.GetProperty("type").GetString() == "app.logout_failed");

        async Task<int> CountAsync()
        {
            await using var scope = app.App.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Logouts.CountAsync();
        }
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://shop.example.com/x#y")]
    [InlineData("https://me:secret@shop.example.com/x")]
    [InlineData("/x")]
    public async Task Panel_ChecksTheLogoutAddress(string uri)
    {
        await using var app = await StartAsync();
        var created = await app.PostAsync<JsonElement>("CreateApp", new { clientId = "new", name = "New", kind = "web", redirectUri = Back });
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(uri)).StatusCode);
        Assert.True((await SaveAsync("https://new.example.com/out")).IsSuccessStatusCode);
        var details = await app.PostAsync<JsonElement>("GetApp", new { id = created.GetProperty("id").GetString() });
        Assert.Equal("https://new.example.com/out", details.GetProperty("settings").GetProperty("backChannelLogoutUri").GetString());

        Task<HttpResponseMessage> SaveAsync(string address) => app.PostAsync("SaveApp", new
        {
            id = created.GetProperty("id").GetString(), name = "New", redirectUris = new[] { Back }, postLogoutRedirectUris = Array.Empty<string>(),
            scopes = Array.Empty<string>(), allowRefreshTokens = false, requireConsent = false, backChannelLogoutUri = address,
        });
    }

    [Theory]
    [InlineData("/.well-known/openid-configuration", "https://anyone.example.com", "*")]
    [InlineData("/connect/keys", "https://anyone.example.com", "*")]
    [InlineData("/connect/keys", null, null)]
    [InlineData("/connect/userinfo", "https://spa.example.com:8443", "https://spa.example.com:8443")]
    [InlineData("/connect/permissions", "https://spa.example.com:8443", "https://spa.example.com:8443")]
    [InlineData("/connect/userinfo", "https://spa.example.com", null)]
    [InlineData("/connect/userinfo", "http://spa.example.com:8443", null)]
    [InlineData("/connect/userinfo", "null", null)]
    // An application with a secret has no scripts that sign in.
    [InlineData("/connect/userinfo", "https://shop.example.com", null)]
    [InlineData("/connect/authorize", "https://spa.example.com:8443", null)]
    [InlineData("/connect/introspect", "https://spa.example.com:8443", null)]
    [InlineData("/account/login", "https://spa.example.com:8443", null)]
    public async Task Cors_LetsInTheSitesOfApplicationsWithoutASecret(string path, string? origin, string? allowed)
    {
        await using var app = await StartAsync();
        await SpaAsync(app);
        var response = await CallAsync(app, HttpMethod.Get, path, origin);
        Assert.Equal(allowed, Header(response, "Access-Control-Allow-Origin"));
        Assert.Null(Header(response, "Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task Cors_AnswersTheQuestionBefore()
    {
        await using var app = await StartAsync();
        var id = await SpaAsync(app);
        var asked = await CallAsync(app, HttpMethod.Options, "/connect/permissions", Spa, "GET");
        Assert.Equal(HttpStatusCode.NoContent, asked.StatusCode);
        Assert.Equal(Spa, Header(asked, "Access-Control-Allow-Origin"));
        Assert.Contains("Authorization", Header(asked, "Access-Control-Allow-Headers"));
        Assert.Contains("Origin", Header(asked, "Vary"));
        asked = await CallAsync(app, HttpMethod.Options, "/connect/token", "https://evil.example.com", "POST");
        Assert.Null(Header(asked, "Access-Control-Allow-Origin"));
        Assert.Null(Header(asked, "Access-Control-Allow-Methods"));

        // At once, not in a minute.
        await app.DoAsync("SetAppEnabled", new { id, enabled = false });
        Assert.Null(Header(await CallAsync(app, HttpMethod.Get, "/connect/userinfo", Spa), "Access-Control-Allow-Origin"));
        await app.DoAsync("SetAppEnabled", new { id, enabled = true });
        Assert.Equal(Spa, Header(await CallAsync(app, HttpMethod.Get, "/connect/userinfo", Spa), "Access-Control-Allow-Origin"));
        await app.DoAsync("DeleteApp", new { id });
        Assert.Null(Header(await CallAsync(app, HttpMethod.Get, "/connect/userinfo", Spa), "Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Cors_WinsOverAPolicyOfTheApplication()
    {
        await using var app = await StartAsync(s =>
        {
            s.AddCors(o => o.AddDefaultPolicy(p => p.SetIsOriginAllowed(_ => true).AllowCredentials()));
        });
        await SpaAsync(app);
        Assert.Equal(Spa, Header(await CallAsync(app, HttpMethod.Get, "/connect/userinfo", Spa), "Access-Control-Allow-Origin"));
        var other = await CallAsync(app, HttpMethod.Get, "/connect/userinfo", "https://evil.example.com");
        Assert.Null(Header(other, "Access-Control-Allow-Origin"));
        Assert.Null(Header(other, "Access-Control-Allow-Credentials"));
        Assert.NotNull(Header(await CallAsync(app, HttpMethod.Get, "/who", Spa), "Access-Control-Allow-Origin"));
    }

    private const string Spa = "https://spa.example.com:8443";

    private static async Task<string> SpaAsync(TestApp app) =>
        (await app.PostAsync<JsonElement>("CreateApp", new { clientId = "spa", name = "Spa", kind = "public", redirectUri = "https://SPA.example.com:8443/back" }))
        .GetProperty("id").GetString()!;

    private static Task<HttpResponseMessage> CallAsync(TestApp app, HttpMethod method, string path, string? origin, string? ask = null)
    {
        var message = new HttpRequestMessage(method, path);
        if (origin is not null)
            message.Headers.Add("Origin", origin);
        if (ask is not null)
            message.Headers.Add("Access-Control-Request-Method", ask);
        return app.Client.SendAsync(message);
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : null;

    [Fact]
    public async Task RequestObjects_AreRefused_AtTheApplication()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);
        var location = (await browser.GetAsync(Authorize("openid") + "&request=eyJhbGciOiJub25lIn0.e30.")).Headers.Location!;
        Assert.StartsWith(Back, location.OriginalString);
        Assert.Contains("error=request_not_supported", location.Query);
        Assert.Contains("state=the-state", location.Query);
        var evil = Authorize("openid").Replace(Uri.EscapeDataString(Back), Uri.EscapeDataString("https://evil.example.com/")) + "&request=eyJhbGciOiJub25lIn0.e30.";
        Assert.StartsWith("/account/request-error", (await browser.GetAsync(evil)).Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("&id_token_hint=nonsense&post_logout_redirect_uri=https%3A%2F%2Fshop.example.com%2Fbye")]
    [InlineData("&id_token_hint=nonsense&client_id=shop")]
    [InlineData("&post_logout_redirect_uri=https%3A%2F%2Fshop.example.com%2Fbye")]
    [InlineData("&post_logout_redirect_uri=https%3A%2F%2Fevil.example.com&client_id=shop")]
    public async Task EndSession_DoesNothing_WhenItIsNotSureWhoAsks(string query)
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);
        var location = (await browser.GetAsync("/connect/endsession?x=1" + query)).Headers.Location!.OriginalString;
        Assert.Equal("/account/request-error?error=invalid_request", location);
        Assert.Equal("alice", await browser.TextAsync("/who"));
        var page = await browser.GetAsync(location);
        Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);
        Assert.Contains("invalid_request", await page.Content.ReadAsStringAsync());
        Assert.DoesNotContain("evil", await browser.TextAsync("/account/request-error?error=<b>evil</b>"));
    }

    [Fact]
    public async Task Pkce_CanBeLeftOut_OnlyWhereTheCodeSaysSo()
    {
        await using var app = await StartAsync();
        await UserAsync(app);
        var browser = await BrowserAsync(app);
        var url = Regex.Replace(Authorize("openid"), "&code_challenge[^&]*", "");
        Assert.DoesNotContain("code=", (await browser.GetAsync(url)).Headers.Location?.OriginalString ?? "");
        var old = url.Replace("client_id=shop", "client_id=old");
        Assert.Contains("code=", (await browser.GetAsync(old)).Headers.Location!.Query);
        // The weak kind stays off, and a code with PKCE needs the verifier.
        Assert.DoesNotContain("code=", (await browser.GetAsync(old + "&code_challenge_method=plain&code_challenge=" + Verifier)).Headers.Location?.OriginalString ?? "");
        var code = QueryHelpers.ParseQuery((await browser.GetAsync(Authorize("openid").Replace("client_id=shop", "client_id=old"))).Headers.Location!.Query)["code"].ToString();
        Assert.False((await RedeemAsync(app, code, verifier: "wrong" + Verifier, client: "old")).IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("shop")]
    [InlineData("https://localhost/")]
    public void AnApi_DoesNotHaveTheNameOfAClientOrOfTheServer(string name) => Assert.Throws<InvalidOperationException>(() =>
    {
        var options = new ServerOptions { Issuer = "https://localhost" };
        options.AddApi(name, a => a.Scopes = ["x"]);
        options.AddClient("shop", c => c.RedirectUris = [Back]);
        options.Validate();
    });

    [Fact]
    public async Task Panel_AnApi_DoesNotTakeTheNameOfAnApplication()
    {
        await using var app = await StartAsync();
        var response = await app.PostAsync("SaveApi", new { name = "shop", isNew = true, title = "Shop", scopes = new[] { new { name = "shop.read" } } });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void Pkce_IsNeededWithoutASecret() => Assert.Throws<InvalidOperationException>(() =>
    {
        var options = new ServerOptions { Issuer = "https://localhost" };
        options.AddClient("spa", c =>
        {
            c.RedirectUris = [Back];
            c.RequirePkce = false;
        });
        options.Validate();
    });

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Browser(TestApp app)
    {
        private readonly Dictionary<string, string> _cookies = [];

        public Task<HttpResponseMessage> GetAsync(string url) => SendAsync(new HttpRequestMessage(HttpMethod.Get, url));

        public async Task<string> TextAsync(string url) => await (await GetAsync(url)).Content.ReadAsStringAsync();

        public Task<HttpResponseMessage> SignInAsync(Uri url, string name = "alice") =>
            PostAsync(url.OriginalString, new() { ["Name"] = name, ["Password"] = Password });

        /// <param name="page">Where the form is.</param>
        /// <param name="form">What is filled in.</param>
        /// <param name="url">Where it goes; the page itself by default.</param>
        public async Task<HttpResponseMessage> PostAsync(string page, Dictionary<string, string> form, string? url = null)
        {
            var token = Regex.Match(await TextAsync(page), "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"(.+?)\"").Groups[1].Value;
            return await SendAsync(new HttpRequestMessage(HttpMethod.Post, url ?? page)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>(form) { ["__RequestVerificationToken"] = token }),
            });
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message)
        {
            if (_cookies.Count > 0)
                message.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
            var response = await app.Client.SendAsync(message);
            if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
                foreach (var pair in cookies.Select(c => c.Split(';')[0].Split('=', 2)))
                    if (pair[1].Length == 0)
                        _cookies.Remove(pair[0]);
                    else
                        _cookies[pair[0]] = pair[1];
            return response;
        }
    }
}
