using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kododo.AuthWay.Account;
using Kododo.AuthWay.Client;
using Kododo.AuthWay.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>A website and an API with AuthWay.Client, next to a real server.</summary>
public class ClientTests
{
    private const string Password = "Passw0rd!";
    private const string Secret = "a-secret-of-the-shop-32-characters";

    [Fact]
    public async Task SignIn_AndOut_AtTheServer()
    {
        await using var world = await World.StartAsync();
        var browser = new Browser(world);
        Assert.Equal("", await browser.TextAsync("http://shop/who"));
        var response = await browser.GoAsync("http://shop/private?x=1");
        Assert.Equal("http://localhost/account/login", response.Uri.GetLeftPart(UriPartial.Path));

        response = await browser.SignInAsync(response.Uri);
        Assert.Equal("http://shop/private?x=1", response.Uri.AbsoluteUri);
        Assert.Equal("alice", response.Text);

        await browser.GoAsync("http://shop/authway/logout", new());
        Assert.Equal("", await browser.TextAsync("http://shop/who"));
        Assert.Equal("", await browser.TextAsync("http://localhost/who"));
    }

    [Theory]
    [InlineData("http://other.shop", false)]
    [InlineData("http://shop:8080", false)]
    [InlineData("null", false)]
    [InlineData("http://shop", true)]
    public async Task SignOut_ComesOnlyFromThisSite(string origin, bool signedOut)
    {
        await using var world = await World.StartAsync();
        var browser = await SignedInAsync(world);

        var response = await browser.GoAsync("http://shop/authway/logout", new(), origin);

        Assert.Equal(signedOut ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.Status);
        Assert.Equal(signedOut ? "" : "alice", await browser.TextAsync("http://shop/who"));
    }

    [Fact]
    public async Task SignOut_AtTheServer_EndsTheSessionHere()
    {
        await using var world = await World.StartAsync();
        var browser = await SignedInAsync(world);
        var other = await SignedInAsync(world);
        Assert.Equal("alice", await browser.TextAsync("http://shop/who"));

        await browser.SubmitAsync("http://localhost/account/logout", []);
        for (var i = 0; i < 100 && await browser.TextAsync("http://shop/who") != ""; i++)
            await Task.Delay(50);

        Assert.Equal("", await browser.TextAsync("http://shop/who"));
        Assert.Equal("alice", await other.TextAsync("http://shop/who"));
    }

    [Theory]
    [InlineData("good", HttpStatusCode.OK)]
    [InlineData("audience", HttpStatusCode.BadRequest)]
    [InlineData("issuer", HttpStatusCode.BadRequest)]
    [InlineData("type", HttpStatusCode.BadRequest)]
    [InlineData("key", HttpStatusCode.BadRequest)]
    [InlineData("expired", HttpStatusCode.BadRequest)]
    [InlineData("nonce", HttpStatusCode.BadRequest)]
    [InlineData("event", HttpStatusCode.BadRequest)]
    [InlineData("session", HttpStatusCode.BadRequest)]
    [InlineData("issued", HttpStatusCode.BadRequest)]
    [InlineData("id", HttpStatusCode.BadRequest)]
    [InlineData("nothing", HttpStatusCode.BadRequest)]
    public async Task BackChannel_TakesOnlyMessagesOfTheServer(string what, HttpStatusCode expected)
    {
        await using var world = await World.StartAsync();
        var options = world.Server.App.Services.GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>().CurrentValue;
        var claims = new Dictionary<string, object> { ["sub"] = "1" };
        if (what != "event")
            claims["events"] = JsonSerializer.SerializeToElement(new Dictionary<string, object> { [ServerLogout.Event] = new { } });
        if (what != "session")
            claims["sid"] = "the-session";
        if (what == "nonce")
            claims["nonce"] = "n";
        if (what != "id")
            claims["jti"] = Guid.NewGuid().ToString("N");
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var now = DateTime.UtcNow;
        var token = what == "nothing" ? "x" : new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = what == "type" ? "JWT" : "logout+jwt",
            Issuer = what == "issuer" ? "http://other/" : "http://localhost/",
            Audience = what == "audience" ? "other" : "shop",
            IssuedAt = what == "issued" ? null : now.AddHours(-1),
            Expires = what == "expired" ? now.AddMinutes(-10) : now.AddMinutes(2),
            SigningCredentials = what == "key" ? new SigningCredentials(new RsaSecurityKey(rsa), "RS256") : options.SigningCredentials[0],
            Claims = claims,
        });

        var response = await world.Shop.GetTestClient().PostAsync(
            "/authway/backchannel", new FormUrlEncodedContent(new Dictionary<string, string> { ["logout_token"] = token }));

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(what == "good", await world.Shop.Services.GetRequiredService<EndedSessions>().ContainsAsync("the-session", default));
    }

    [Fact]
    public async Task BackChannel_TakesAMessageOnce()
    {
        await using var world = await World.StartAsync();
        var options = world.Server.App.Services.GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>().CurrentValue;
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = "logout+jwt",
            Issuer = "http://localhost/",
            Audience = "shop",
            IssuedAt = now,
            Expires = now.AddMinutes(2),
            SigningCredentials = options.SigningCredentials[0],
            Claims = new Dictionary<string, object>
            {
                ["sub"] = "1", ["sid"] = "the-session", ["jti"] = "one",
                ["events"] = JsonSerializer.SerializeToElement(new Dictionary<string, object> { [ServerLogout.Event] = new { } }),
            },
        });

        Assert.Equal(HttpStatusCode.OK, await PostAsync());
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync());

        async Task<HttpStatusCode> PostAsync() => (await world.Shop.GetTestClient().PostAsync(
            "/authway/backchannel", new FormUrlEncodedContent(new Dictionary<string, string> { ["logout_token"] = token }))).StatusCode;
    }

    [Fact]
    public async Task Website_KnowsThePermissions_AndRenewsTheToken()
    {
        var time = new Clock();
        await using var world = await World.StartAsync(time: time);
        var browser = await SignedInAsync(world);
        Assert.Equal(HttpStatusCode.OK, (await browser.GoAsync("http://shop/edit")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GoAsync("http://shop/delete")).Status);
        var before = await browser.TextAsync("http://shop/token");
        Assert.NotEmpty(before);
        Assert.Equal("Seller", await browser.TextAsync("http://shop/roles"));

        await world.Server.DoAsync("SetUserRoles", new { id = world.Alice, roles = new[] { "Boss" } });
        time.Now += TimeSpan.FromMinutes(4.5);
        // At the same time, all with the old refresh token.
        var cookies = Enumerable.Range(0, 8).Select(_ => browser.Copy().TextAsync("http://shop/token")).ToList();
        var after = await Task.WhenAll(cookies);

        Assert.Single(after.Distinct());
        Assert.NotEqual(before, after[0]);
        Assert.Equal("Boss", await browser.TextAsync("http://shop/roles"));
        Assert.Equal(HttpStatusCode.OK, (await browser.GoAsync("http://shop/delete")).Status);
        Assert.Equal("alice", await browser.TextAsync("http://shop/who"));
    }

    [Fact]
    public async Task Website_SignsOut_WhenTheServerDoesNotRenew()
    {
        var time = new Clock();
        await using var world = await World.StartAsync(time: time, backChannel: false);
        var browser = await SignedInAsync(world);
        await world.Server.DoAsync("LockUser", new { id = world.Alice });
        Assert.Equal("alice", await browser.TextAsync("http://shop/who"));
        time.Now += TimeSpan.FromMinutes(4.5);
        Assert.Equal("", await browser.TextAsync("http://shop/who"));
    }

    [Fact]
    public async Task Website_StaysSignedIn_WhileTheServerIsDown()
    {
        var time = new Clock();
        await using var world = await World.StartAsync(time: time);
        var browser = await SignedInAsync(world);
        world.ToServer.Down = true;
        time.Now += TimeSpan.FromMinutes(4.5);
        Assert.Equal("alice", await browser.TextAsync("http://shop/who"));
        // Nobody can say whether the permission is there.
        Assert.Equal(503, (await Assert.ThrowsAsync<BadHttpRequestException>(() => browser.GoAsync("http://shop/edit"))).StatusCode);
        world.ToServer.Down = false;
        Assert.Equal(HttpStatusCode.OK, (await browser.GoAsync("http://shop/edit")).Status);
    }

    [Fact]
    public async Task Website_DoesNotUseAnOldToken_WhileTheServerIsDown()
    {
        var time = new Clock();
        await using var world = await World.StartAsync(PermissionMode.Token, time: time);
        var browser = await SignedInAsync(world);
        world.ToServer.Down = true;
        time.Now += TimeSpan.FromMinutes(6);
        Assert.Equal("alice", await browser.TextAsync("http://shop/who"));
        Assert.Equal(503, (await Assert.ThrowsAsync<BadHttpRequestException>(() => browser.GoAsync("http://shop/edit"))).StatusCode);
        world.ToServer.Down = false;
        time.Now += TimeSpan.FromSeconds(20);
        Assert.Equal(HttpStatusCode.OK, (await browser.GoAsync("http://shop/edit")).Status);
    }

    [Fact]
    public async Task Website_AfterARenewalFails_WaitsInsteadOfAskingWithEveryRequest()
    {
        var time = new Clock();
        await using var world = await World.StartAsync(time: time);
        var browser = await SignedInAsync(world);
        var other = await SignedInAsync(world);
        var before = await browser.TextAsync("http://shop/token");
        var otherBefore = await other.TextAsync("http://shop/token");
        world.ToServer.Down = true;
        time.Now += TimeSpan.FromMinutes(4.5);
        Assert.Equal("alice", await browser.TextAsync("http://shop/who"));
        var asked = world.ToServer.Count;

        Assert.Equal("alice", await browser.TextAsync("http://shop/who"));
        Assert.Equal("alice", await other.TextAsync("http://shop/who"));
        Assert.Equal(asked, world.ToServer.Count);

        world.ToServer.Down = false;
        time.Now += TimeSpan.FromSeconds(20);
        Assert.NotEqual(before, await browser.TextAsync("http://shop/token"));
        Assert.NotEqual(otherBefore, await other.TextAsync("http://shop/token"));
    }

    [Fact]
    public async Task Website_SignsOut_WhenTheApplicationIsTurnedOff()
    {
        var time = new Clock();
        await using var world = await World.StartAsync(time: time, backChannel: false);
        var browser = await SignedInAsync(world);
        var apps = await world.Server.PostAsync<JsonElement>("GetApps");
        var id = apps.EnumerateArray().First(a => a.GetProperty("clientId").GetString() == "shop").GetProperty("id").GetString();
        await world.Server.DoAsync("SetAppEnabled", new { id, enabled = false });
        time.Now += TimeSpan.FromMinutes(4.5);
        Assert.Equal("", await browser.TextAsync("http://shop/who"));
    }

    [Fact]
    public async Task Website_TellsScripts_InsteadOfSendingThemAway()
    {
        await using var world = await World.StartAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, "/private");
        request.Headers.Add("Sec-Fetch-Mode", "cors");
        Assert.Equal(HttpStatusCode.Unauthorized, (await world.Shop.GetTestClient().SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("//evil.example.com")]
    [InlineData("https://evil.example.com")]
    [InlineData("/\\evil.example.com")]
    public async Task Login_ComesBackOnlyToThisSite(string url)
    {
        await using var world = await World.StartAsync();
        var browser = new Browser(world);
        var response = await browser.GoAsync("http://shop/authway/login?returnUrl=" + Uri.EscapeDataString(url));
        Assert.Equal("http://shop/", (await browser.SignInAsync(response.Uri)).Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData(PermissionMode.Server)]
    [InlineData(PermissionMode.Token)]
    [InlineData(PermissionMode.None)]
    public async Task Api_RequiresPermissions_InEveryMode(PermissionMode mode)
    {
        await using var world = await World.StartAsync(mode);
        var token = await (await SignedInAsync(world)).TextAsync("http://shop/token");

        Assert.Equal(HttpStatusCode.OK, await world.ApiAsync("/private", token));
        Assert.Equal(mode == PermissionMode.None ? HttpStatusCode.Forbidden : HttpStatusCode.OK, await world.ApiAsync("/edit", token));
        Assert.Equal(HttpStatusCode.Forbidden, await world.ApiAsync("/delete", token));
        Assert.Equal(HttpStatusCode.Unauthorized, await world.ApiAsync("/edit", null));

        await world.Server.DoAsync("SetUserRoles", new { id = world.Alice, roles = new[] { "Boss" } });
        Assert.Equal(mode == PermissionMode.Server ? HttpStatusCode.OK : HttpStatusCode.Forbidden, await world.ApiAsync("/delete", token));
    }

    [Fact]
    public async Task Api_RefusesOtherTokens()
    {
        await using var world = await World.StartAsync();
        var browser = await SignedInAsync(world);
        var idToken = await browser.TextAsync("http://shop/id-token");
        Assert.NotEmpty(idToken);
        Assert.Equal(HttpStatusCode.Unauthorized, await world.ApiAsync("/private", idToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await world.ApiAsync("/private", await world.MachineTokenAsync("stock")));
        var token = await world.MachineTokenAsync("orders");
        Assert.Equal(HttpStatusCode.OK, await world.ApiAsync("/private", token));
        Assert.Equal(HttpStatusCode.Forbidden, await world.ApiAsync("/edit", token));
    }

    [Fact]
    public async Task Api_AsksAgain_WhenTheUserIsLocked_AndSaysWhenItCannot()
    {
        await using var world = await World.StartAsync();
        var token = await (await SignedInAsync(world)).TextAsync("http://shop/token");
        Assert.Equal(HttpStatusCode.OK, await world.ApiAsync("/edit", token));
        world.ToServer.Down = true;
        Assert.Equal(503, (await Assert.ThrowsAsync<BadHttpRequestException>(() => world.ApiAsync("/edit", token))).StatusCode);
        world.ToServer.Down = false;
        await world.Server.DoAsync("LockUser", new { id = world.Alice });
        Assert.Equal(HttpStatusCode.Forbidden, await world.ApiAsync("/edit", token));
    }

    [Fact]
    public async Task Api_RemembersThePermissions_ForAsLongAsItIsTold()
    {
        await using var world = await World.StartAsync(cache: TimeSpan.FromMinutes(1));
        var token = await (await SignedInAsync(world)).TextAsync("http://shop/token");
        Assert.Equal(HttpStatusCode.OK, await world.ApiAsync("/edit", token));
        var asked = world.ToServer.Count;
        Assert.Equal(HttpStatusCode.OK, await world.ApiAsync("/edit", token));
        Assert.Equal(asked, world.ToServer.Count);
    }

    [Fact]
    public async Task WebsiteAndApi_InOneApplication()
    {
        await using var world = await World.StartAsync(both: true);
        var browser = await SignedInAsync(world);
        var token = await browser.TextAsync("http://shop/token");
        Assert.Equal(HttpStatusCode.OK, (await browser.GoAsync("http://shop/edit")).Status);
        Assert.Equal(HttpStatusCode.OK, await ShopAsync(token));
        Assert.Equal(HttpStatusCode.Unauthorized, await ShopAsync("nonsense"));

        async Task<HttpStatusCode> ShopAsync(string bearer)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/edit");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            return (await world.Shop.GetTestClient().SendAsync(request)).StatusCode;
        }
    }

    [Fact]
    public async Task Permissions_AreNotTakenFromOtherIdentities()
    {
        var checker = new ClientPermissionChecker();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("authway_permissions", "token"), new Claim("permissions", "orders.edit")], "Other"));
        Assert.False(await checker.HasPermissionAsync(user, "orders.edit", default));
        Assert.Empty(await checker.GetPermissionsAsync(user, default));
        await Assert.ThrowsAsync<NotSupportedException>(() => checker.HasPermissionAsync("1", "orders.edit", default));
    }

    [Fact]
    public void Options_AreChecked()
    {
        var builder = WebApplication.CreateBuilder();
        Assert.Throws<InvalidOperationException>(() => builder.AddAuthWayApi(o => o.Name = "orders"));
        Assert.Throws<InvalidOperationException>(() => builder.AddAuthWayApi(o => (o.Name, o.Authority) = ("orders", "http://localhost")));
        Assert.Throws<InvalidOperationException>(() => builder.AddAuthWaySignIn(o => o.Authority = "https://localhost"));
        Assert.Throws<InvalidOperationException>(() => builder.AddAuthWaySignIn(o =>
            (o.Authority, o.ClientId, o.Scopes) = ("https://localhost", "shop", ["profile", "orders"])));
        builder.AddAuthWayApi(o => (o.Name, o.Authority) = ("orders", "https://localhost"));
        Assert.Throws<InvalidOperationException>(() => builder.AddAuthWayApi(o => (o.Name, o.Authority) = ("orders", "https://localhost")));
    }

    private static async Task<Browser> SignedInAsync(World world)
    {
        var browser = new Browser(world);
        var response = await browser.GoAsync("http://shop/private");
        Assert.Equal("alice", (await browser.SignInAsync(response.Uri)).Text);
        return browser;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>From one application to another; it can be cut.</summary>
    private sealed class Wire : HttpMessageHandler
    {
        private HttpMessageInvoker? _to;
        private int _count;

        public bool Down { get; set; }

        public int Count => _count;

        public void Connect(WebApplication app) => _to = new HttpMessageInvoker(app.GetTestServer().CreateHandler());

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _count);
            return Down || _to is null ? throw new HttpRequestException("The server is down.") : _to.SendAsync(request, cancellationToken);
        }
    }

    private sealed class World : IAsyncDisposable
    {
        public required TestApp Server { get; init; }

        public required WebApplication Shop { get; init; }

        public required WebApplication Api { get; init; }

        public required Wire ToServer { get; init; }

        public required string Alice { get; init; }

        public static async Task<World> StartAsync(
            PermissionMode mode = PermissionMode.Server, TimeProvider? time = null, TimeSpan cache = default, bool backChannel = true,
            bool both = false)
        {
            var toShop = new Wire();
            var server = await TestApp.StartAsync(
                services: s =>
                {
                    s.AddIdentityCore<AppUser>().AddSignInManager();
                    s.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
                    s.AddSingleton(new LogoutHttp(toShop));
                },
                configure: x =>
                {
                    x.AddPermissions(new PermissionDefinition("orders.edit", "Orders"), new PermissionDefinition("orders.delete", "Orders"));
                    x.AddSessions();
                    x.AddAccountPages();
                    x.AddServer(s =>
                    {
                        s.Issuer = "http://localhost";
                        s.AllowHttp = true;
                        s.Permissions = mode;
                        s.AddApi("orders", a => a.Permissions = ["orders"]);
                        s.AddApi("stock", a => a.Permissions = ["stock"]);
                        s.AddClient("shop", c =>
                        {
                            c.Secret = Secret;
                            c.RedirectUris = ["http://shop/signin-oidc"];
                            c.PostLogoutRedirectUris = ["http://shop/signout-callback-oidc"];
                            c.BackChannelLogoutUri = backChannel ? "http://shop/authway/backchannel" : null;
                            c.Scopes = ["profile", "email", "roles", "orders"];
                            c.AllowRefreshTokens = true;
                        });
                        s.AddClient("robot", c =>
                        {
                            c.Secret = Secret;
                            c.Scopes = ["orders", "stock"];
                            c.AllowClientCredentials = true;
                        });
                    });
                },
                endpoints: app =>
                {
                    app.MapAuthWayAccount();
                    app.MapAuthWayServer();
                    app.MapGet("/who", (HttpContext context) => context.User.Identity?.Name ?? "");
                });
            foreach (var (role, permissions) in new[] { ("Seller", new[] { "orders.edit" }), ("Boss", ["orders.edit", "orders.delete"]) })
            {
                var id = await server.CreateRoleAsync(role);
                foreach (var permission in permissions)
                    await server.DoAsync("SetRolePermission", new { roleId = id, permission, granted = true });
            }
            var alice = await server.CreateUserAsync("alice", "alice@example.com", Password);
            await server.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Seller" } });

            var toServer = new Wire();
            toServer.Connect(server.App);
            var shop = await AppAsync(builder =>
            {
                if (time is not null)
                    builder.Services.AddSingleton(time);
                builder.AddAuthWaySignIn(o =>
                {
                    Common(o);
                    o.ClientId = "shop";
                    o.ClientSecret = Secret;
                    o.Scopes = ["profile", "email", "roles", "orders", "offline_access"];
                });
                if (both)
                    builder.AddAuthWayApi(Api);
            }, app => app.MapAuthWaySignIn());
            toShop.Connect(shop);
            return new World
            {
                Server = server, Shop = shop, ToServer = toServer, Alice = alice,
                Api = await AppAsync(builder => builder.AddAuthWayApi(Api), _ => { }),
            };

            void Api(AuthWayApiOptions o)
            {
                Common(o);
                o.Name = "orders";
            }

            void Common(AuthWayClientOptions o)
            {
                o.Authority = "http://localhost";
                o.AllowHttp = true;
                o.BackchannelHttpHandler = toServer;
                o.PermissionCacheTime = cache;
            }
        }

        public async Task<HttpStatusCode> ApiAsync(string path, string? token)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (token is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return (await Api.GetTestClient().SendAsync(request)).StatusCode;
        }

        public async Task<string> MachineTokenAsync(string scope)
        {
            var response = await Server.Client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = "robot", ["client_secret"] = Secret, ["scope"] = scope,
            }));
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("access_token").GetString()!;
        }

        public async ValueTask DisposeAsync()
        {
            await Shop.DisposeAsync();
            await Api.DisposeAsync();
            await Server.DisposeAsync();
        }

        private static async Task<WebApplication> AppAsync(Action<WebApplicationBuilder> configure, Action<WebApplication> map)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
            builder.WebHost.UseTestServer();
            configure(builder);
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            map(app);
            app.MapGet("/", () => "home");
            app.MapGet("/who", (HttpContext context) => context.User.Identity?.Name ?? "");
            app.MapGet("/private", (HttpContext context) => context.User.Identity?.Name ?? "").RequireAuthorization();
            app.MapGet("/edit", () => "ok").RequirePermission("orders.edit");
            app.MapGet("/delete", () => "ok").RequirePermission("orders.delete");
            app.MapGet("/token", async (HttpContext context) => { return Results.Text(await context.GetTokenAsync("access_token") ?? ""); });
            app.MapGet("/id-token", async (HttpContext context) => { return Results.Text(await context.GetTokenAsync("id_token") ?? ""); });
            app.MapGet("/roles", (HttpContext context) => string.Join(",", context.User.FindAll("role").Select(c => c.Value)));
            await app.StartAsync();
            return app;
        }
    }

    private sealed record Page(Uri Uri, HttpStatusCode Status, string Text);

    /// <summary>Follows redirects from one site to the other, with cookies for each.</summary>
    private sealed class Browser(World world)
    {
        private readonly Dictionary<(string Host, string Name), string> _cookies = [];

        public Browser Copy()
        {
            var copy = new Browser(world);
            foreach (var (key, value) in _cookies)
                copy._cookies[key] = value;
            return copy;
        }

        public async Task<string> TextAsync(string url) => (await GoAsync(url)).Text;

        public Task<Page> SignInAsync(Uri login) =>
            SubmitAsync(login.AbsoluteUri, new() { ["Name"] = "alice", ["Password"] = Password });

        public async Task<Page> SubmitAsync(string url, Dictionary<string, string> form)
        {
            var token = Regex.Match(await TextAsync(url), "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"(.+?)\"").Groups[1].Value;
            return await GoAsync(url, new(form) { ["__RequestVerificationToken"] = token });
        }

        public async Task<Page> GoAsync(string url, Dictionary<string, string>? form = null, string? origin = null)
        {
            var uri = new Uri(url);
            for (var i = 0; i < 12; i++)
            {
                var message = new HttpRequestMessage(form is null ? HttpMethod.Get : HttpMethod.Post, uri);
                if (form is not null)
                    message.Content = new FormUrlEncodedContent(form);
                if (origin is not null)
                    message.Headers.Add("Origin", origin);
                form = null;
                origin = null;
                var cookies = _cookies.Where(c => c.Key.Host == uri.Host).Select(c => $"{c.Key.Name}={c.Value}").ToList();
                if (cookies.Count > 0)
                    message.Headers.Add("Cookie", string.Join("; ", cookies));
                var client = uri.Host == "shop" ? world.Shop.GetTestServer().CreateClient() : world.Server.Client;
                var response = await client.SendAsync(message);
                if (response.Headers.TryGetValues("Set-Cookie", out var set))
                    foreach (var pair in set.Select(c => c.Split(';')[0].Split('=', 2)))
                        if (pair[1].Length == 0)
                            _cookies.Remove((uri.Host, pair[0]));
                        else
                            _cookies[(uri.Host, pair[0])] = pair[1];
                if (response.Headers.Location is not { } location)
                    return new Page(uri, response.StatusCode, await response.Content.ReadAsStringAsync());
                uri = new Uri(uri, location);
            }
            throw new InvalidOperationException("Too many redirects.");
        }
    }
}
