using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Kododo.AuthWay.Account;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Events;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>The account pages, as a browser uses them: forms with antiforgery tokens, and cookies.</summary>
public class AccountTests
{
    private const string Password = "Passw0rd!";

    private static readonly AccountOptions Limits = new();

    [Fact]
    public async Task SignsIn_AndGoesBack_OnlyWithinTheApplication()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", "alice@example.com", Password);

        var browser = new Browser(app);
        var response = await browser.SubmitAsync("/account/login?returnUrl=%2Fwho", new() { ["Name"] = "alice", ["Password"] = Password });
        Assert.Equal("/who", response.Headers.Location!.OriginalString);
        Assert.Equal("alice", await browser.TextAsync("/who"));

        foreach (var evil in new[] { "https%3A%2F%2Fevil.example", "%2F%2Fevil.example", "%2F%5Cevil.example" })
        {
            response = await new Browser(app).SubmitAsync($"/account/login?returnUrl={evil}", new() { ["Name"] = "alice", ["Password"] = Password });
            Assert.Equal("/", response.Headers.Location!.OriginalString);
        }
    }

    [Theory]
    [InlineData("alice", "wrong")]
    [InlineData("nobody", Password)]
    [InlineData("alice@example.com", Password)] // Addresses need not be unique here.
    public async Task AFailedSignIn_SaysTheSame(string name, string password)
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", "alice@example.com", Password);

        var response = await new Browser(app).SubmitAsync("/account/login", new() { ["Name"] = name, ["Password"] = password });

        Assert.Contains("Sign-in failed. The name or the password is wrong", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SignsInWithAnEmail_WhenAddressesAreUnique()
    {
        await using var app = await StartAsync(identity: o => o.User.RequireUniqueEmail = true);
        await app.CreateUserAsync("alice", "alice@example.com", Password);

        var response = await new Browser(app).SubmitAsync("/account/login", new() { ["Name"] = "alice@example.com", ["Password"] = Password });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task AFormWithoutTheAntiforgeryToken_IsRejected()
    {
        await using var app = await StartAsync();

        var response = await app.Client.PostAsync(
            "/account/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["Name"] = "a", ["Password"] = "b" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Pages_AreNotCachedOrFramed_AndTheOnesOfTheUserNeedSigningIn()
    {
        await using var app = await StartAsync();

        var login = await app.Client.GetAsync("/account/login");
        var profile = await app.Client.GetAsync("/account/profile");

        Assert.True(login.Headers.CacheControl!.NoStore);
        Assert.Equal("frame-ancestors 'none'", login.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("same-origin", login.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal(HttpStatusCode.Redirect, profile.StatusCode);
        Assert.StartsWith("/account/login?ReturnUrl=", profile.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task ThePath_CanBeChanged_AndTheColor()
    {
        await using var app = await StartAsync(o =>
        {
            o.Path = "/me/";
            o.AccentColor = "#00ff00";
        });

        Assert.Contains("/me/assets/account.css", await app.Client.GetStringAsync("/me/login"));
        Assert.Contains($"--accent: {Accent.For("#00ff00", dark: true)}", await app.Client.GetStringAsync("/me/assets/account.css"));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/account/login")).StatusCode);
    }

    [Fact]
    public async Task DemoAccount_IsShownOnTheSignInPage_OnlyWhenSet()
    {
        await using (var app = await StartAsync())
            Assert.DoesNotContain("demo-account", await app.Client.GetStringAsync("/account/login"));

        await using (var app = await StartAsync(account: o => o.DemoAccount = new("admin@acme.example", "Demo-Passw0rd!", "Sees the whole panel.")))
        {
            var page = await app.Client.GetStringAsync("/account/login");
            Assert.Contains("demo-account", page);
            Assert.Contains("<code>admin@acme.example</code>", page);
            Assert.Contains("data-demo-password=\"Demo-Passw0rd!\"", page);
            Assert.Contains("Sees the whole panel.", page);
        }
    }

    [Fact]
    public async Task Registration_IsClosedByDefault()
    {
        await using var app = await StartAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/account/register")).StatusCode);
        Assert.DoesNotContain("/account/register", await app.Client.GetStringAsync("/account/login"));
    }

    [Fact]
    public async Task ARegisteredUser_ConfirmsTheEmail_ThenSignsIn()
    {
        await using var app = await StartAsync(o => o.AllowRegistration = true, o => o.SignIn.RequireConfirmedEmail = true);
        var browser = new Browser(app);
        var form = new Dictionary<string, string> { ["Email"] = "new@example.com", ["Password"] = Password, ["Repeated"] = Password };

        var registered = await (await browser.SubmitAsync("/account/register", form)).Content.ReadAsStringAsync();
        // The same answer for an address with an account.
        var again = await (await browser.SubmitAsync("/account/register", form)).Content.ReadAsStringAsync();
        Assert.Contains("an email with a link is on its way", registered);
        Assert.Contains("an email with a link is on its way", again);

        var signIn = new Dictionary<string, string> { ["Name"] = "new@example.com", ["Password"] = Password };
        Assert.Equal(HttpStatusCode.OK, (await browser.SubmitAsync("/account/login", signIn)).StatusCode);

        var link = (await Mail(app).NextAsync("new@example.com")).Link;
        Assert.StartsWith("https://app.example.com/account/confirm-email?", link);
        var confirmed = await browser.SubmitAsync(new Uri(link).PathAndQuery, []);
        Assert.Contains("The email address is confirmed.", await confirmed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await browser.SubmitAsync("/account/login", signIn)).StatusCode);
    }

    [Fact]
    public async Task AForgottenPassword_IsResetOnce()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        var browser = new Browser(app);

        var unknown = await (await browser.SubmitAsync("/account/forgot-password", new() { ["Email"] = "nobody@example.com" })).Content.ReadAsStringAsync();
        var known = await (await browser.SubmitAsync("/account/forgot-password", new() { ["Email"] = "alice@example.com" })).Content.ReadAsStringAsync();
        Assert.Contains("If there is an account with this address", unknown);
        Assert.Contains("If there is an account with this address", known);

        var link = new Uri((await Mail(app).NextAsync("alice@example.com")).Link).PathAndQuery;
        var form = new Dictionary<string, string> { ["Password"] = "N3w-Passw0rd!", ["Repeated"] = "N3w-Passw0rd!" };
        Assert.Contains("The password is set.", await (await browser.SubmitAsync(link, form)).Content.ReadAsStringAsync());
        Assert.Contains("no longer valid", await (await browser.SubmitAsync(link, form)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await browser.SignInAsync("alice", "N3w-Passw0rd!")).StatusCode);
        Assert.DoesNotContain(Mail(app).Sent, m => m.To == "nobody@example.com");
    }

    [Fact]
    public async Task EmailsToAnAddress_AndFromOneClient_AreLimited_WithTheSameAnswer()
    {
        await using var app = await StartAsync(o => o.AllowRegistration = true);
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.CreateUserAsync("bob", "bob@example.com", Password);
        var browser = new Browser(app);

        for (var i = 0; i < Limits.EmailsPerAddress + 2; i++)
            Assert.Contains("If there is an account with this address", await ForgotAsync("alice@example.com"));
        for (var i = Limits.EmailsPerAddress + 2; i < Limits.RequestsPerClient; i++)
            Assert.Contains("If there is an account with this address", await ForgotAsync($"nobody{i}@example.com"));
        Assert.Contains("If there is an account with this address", await ForgotAsync("bob@example.com"));
        var registered = await browser.SubmitAsync(
            "/account/register", new() { ["Email"] = "new@example.com", ["Password"] = Password, ["Repeated"] = Password });

        Assert.Contains("Too many tries. Try again later.", await registered.Content.ReadAsStringAsync());
        for (var i = 0; i < 100 && Mail(app).Sent.Count(m => m.To == "alice@example.com") < Limits.EmailsPerAddress; i++)
            await Task.Delay(50);
        await Task.Delay(300);
        Assert.Equal(Limits.EmailsPerAddress, Mail(app).Sent.Count(m => m.To == "alice@example.com"));
        Assert.DoesNotContain(Mail(app).Sent, m => m.To != "alice@example.com");

        async Task<string> ForgotAsync(string email) =>
            await (await browser.SubmitAsync("/account/forgot-password", new() { ["Email"] = email })).Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task TheLimits_AreInTheOptions_AndRegistrationCountsOnlyAccounts()
    {
        await using var app = await StartAsync(o => (o.AllowRegistration, o.RequestsPerClient) = (true, 2));

        // A password the rules refuse sends nothing, so it does not count.
        for (var i = 0; i < 3; i++)
            Assert.Contains("The password needs", await RegisterAsync($"weak{i}@example.com", "weak"));
        Assert.DoesNotContain("Too many tries", await RegisterAsync("a@example.com", Password));
        Assert.DoesNotContain("Too many tries", await RegisterAsync("b@example.com", Password));
        Assert.Contains("Too many tries. Try again later.", await RegisterAsync("c@example.com", Password));

        await Mail(app).NextAsync("a@example.com");
        await Mail(app).NextAsync("b@example.com");
        Assert.DoesNotContain(Mail(app).Sent, m => m.To.StartsWith("weak", StringComparison.Ordinal) || m.To == "c@example.com");

        async Task<string> RegisterAsync(string email, string password) =>
            await (await new Browser(app).SubmitAsync(
                "/account/register", new() { ["Email"] = email, ["Password"] = password, ["Repeated"] = password }))
                .Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task AnExternalRegistration_SendsInTheBackground_WithinTheLimits()
    {
        await using var app = await StartAsync(o => (o.AllowRegistration, o.RequestsPerClient) = (true, 1));

        foreach (var (key, email) in new[] { ("1", "a@example.com"), ("2", "b@example.com") })
        {
            var browser = new Browser(app);
            await browser.GetAsync($"/external?key={key}");
            Assert.Contains("name=\"Email\"", await browser.TextAsync("/account/external-login"));
            var done = await browser.SubmitAsync("/account/external-login", new() { ["Email"] = email });
            Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
            Assert.Equal(email, await browser.TextAsync("/who"));
        }

        // The second account is there, but its email is one too many.
        await Mail(app).NextAsync("a@example.com");
        await Task.Delay(300);
        Assert.DoesNotContain(Mail(app).Sent, m => m.To == "b@example.com");
    }

    [Fact]
    public async Task ChangesOfTheEmail_AreLimited_ForTheUser()
    {
        await using var app = await StartAsync(o => o.RequestsPerClient = 2);
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);

        Assert.DoesNotContain("Too many tries", await ChangeAsync("x@example.com"));
        Assert.DoesNotContain("Too many tries", await ChangeAsync("y@example.com"));
        Assert.Contains("Too many tries. Try again later.", await ChangeAsync("z@example.com"));

        await Mail(app).NextAsync("y@example.com");
        Assert.DoesNotContain(Mail(app).Sent, m => m.To == "z@example.com");

        async Task<string> ChangeAsync(string email) =>
            await (await browser.SubmitAsync("/account/profile", new() { ["NewEmail"] = email, ["CurrentPassword"] = Password }, "Email"))
                .Content.ReadAsStringAsync();
    }

    [Theory]
    [InlineData("203.0.113.5", "203.0.113.5")]
    [InlineData("::ffff:203.0.113.5", "203.0.113.5")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:ffff::1", "2001:db8:1:2::/64")]
    public void Clients_AreIPv4Addresses_OrIPv6Networks(string address, string client) =>
        Assert.Equal(client, AccountLimits.Client(IPAddress.Parse(address)));

    [Fact]
    public void AnAddress_CountsOnlyWithinTheLimitOfTheClient()
    {
        using var limits = new AccountLimits(new AccountOptions { RequestsPerClient = 1, EmailsPerAddress = 1 });

        Assert.True(limits.TryTake(Client("203.0.113.5"), "a@example.com"));
        Assert.False(limits.TryTake(Client("::ffff:203.0.113.5"), "b@example.com"));
        // The client over its limit did not use up the address.
        Assert.True(limits.TryTake(Client("2001:db8::1"), "b@example.com"));
        Assert.False(limits.TryTake(Client("2001:db8::2"), "c@example.com"));
        Assert.True(limits.TryTake(Client("2001:db8:0:1::1"), "c@example.com"));
        Assert.False(limits.TryTake(Client("198.51.100.1"), "c@example.com"));

        static HttpContext Client(string address) =>
            new DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse(address) } };
    }


    [Theory]
    [InlineData(0, 10, 15)]
    [InlineData(3, 0, 15)]
    [InlineData(3, 10, 0)]
    public void TheLimits_MustBeSomething(int emails, int requests, int minutes)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddIdentityCore<AppUser>();

        Assert.Throws<ArgumentException>(() => builder.AddAuthWay<AppUser, Guid>(x => x.AddAccountPages(o =>
            (o.EmailsPerAddress, o.RequestsPerClient, o.LimitWindow) = (emails, requests, TimeSpan.FromMinutes(minutes)))));
    }

    [Fact]
    public async Task WithConfirmationRequired_ThereIsNoRegistration_WithoutEmails()
    {
        // Without an address for links, and without a sender: nobody could confirm the address and sign in.
        await using (var app = await StartAsync(o => (o.PublicUrl, o.AllowRegistration) = (null, true), o => o.SignIn.RequireConfirmedEmail = true))
            await AssertClosedAsync(app);
        await using (var app = await StartAsync(o => o.AllowRegistration = true, o => o.SignIn.RequireConfirmedAccount = true, email: false))
            await AssertClosedAsync(app);
        await using (var app = await StartAsync(o => o.AllowRegistration = true, email: false))
            Assert.Equal(HttpStatusCode.OK, (await app.Client.GetAsync("/account/register")).StatusCode);

        static async Task AssertClosedAsync(TestApp app)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/account/register")).StatusCode);
            Assert.DoesNotContain("/account/register", await app.Client.GetStringAsync("/account/login"));
        }
    }

    [Fact]
    public async Task WithoutAnAddressForLinks_NothingSendsThem_ButThePanelStillCreatesThem()
    {
        // Outside Development, with any host allowed, whoever sends the request would choose the host of the link.
        await using var app = await StartAsync(o => (o.PublicUrl, o.AllowRegistration) = (null, true));
        var alice = await app.CreateUserAsync("alice", "alice@example.com");
        var browser = new Browser(app);

        Assert.DoesNotContain("forgot-password", await app.Client.GetStringAsync("/account/login"));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/account/forgot-password")).StatusCode);
        var form = new Dictionary<string, string> { ["Email"] = "new@example.com", ["Password"] = Password, ["Repeated"] = Password };
        Assert.NotEqual(HttpStatusCode.InternalServerError, (await browser.SubmitAsync("/account/register", form)).StatusCode);

        // For the administrator who asked for it, so the host of the request is theirs.
        var link = (await app.PostAsync<LinkAnswer>("CreatePasswordLink", new { id = alice })).Link;
        Assert.Contains("/account/reset-password?", link);
        await Task.Delay(200);
        Assert.Empty(Mail(app).Sent);
    }

    [Theory]
    [InlineData(null, "Production", null, "default", false)]
    [InlineData(null, "Production", "*", "default", false)]
    [InlineData(null, "Development", "*", "default", true)]
    [InlineData(null, "Production", "app.example.com", "default", true)]
    [InlineData("https://app.example.com", "Production", "*", "default", true)]
    [InlineData(null, "Production", "app.example.com", "slim", true)]
    // Nothing filters the hosts: AllowedHosts does nothing, also with AddHostFiltering but no UseHostFiltering.
    [InlineData(null, "Production", "app.example.com", "empty", false)]
    [InlineData(null, "Production", "app.example.com", "empty+filtering", false)]
    // The host comes from X-Forwarded-Host, after the filtering.
    [InlineData(null, "Production", "app.example.com", "forwarded", false)]
    [InlineData(null, "Production", "app.example.com", "forwarded+hosts", true)]
    [InlineData("https://app.example.com", "Production", null, "forwarded", true)]
    public async Task AnAddressForLinks_IsKnownOnlyWhereTheRequestCannotChooseIt(
        string? publicUrl, string environment, string? allowedHosts, string how, bool known)
    {
        var settings = new WebApplicationOptions { EnvironmentName = environment };
        var builder = how switch
        {
            "slim" => WebApplication.CreateSlimBuilder(settings),
            "empty" or "empty+filtering" => WebApplication.CreateEmptyBuilder(settings),
            _ => WebApplication.CreateBuilder(settings),
        };
        builder.WebHost.UseTestServer();
        builder.Configuration["AllowedHosts"] = allowedHosts;
        if (how == "empty+filtering")
        {
            builder.Services.AddHostFiltering(o => o.AllowedHosts = [.. allowedHosts!.Split(';')]);
            builder.Services.AddRouting();
        }
        if (how.StartsWith("forwarded", StringComparison.Ordinal))
            builder.Services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedHost;
                if (how == "forwarded+hosts")
                    o.AllowedHosts = ["app.example.com"];
            });
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();

        Assert.Equal(known, LinkAddress.IsKnown(new AccountOptions { PublicUrl = publicUrl }, app.Environment, scope.ServiceProvider));
        if (how == "empty+filtering")
        {
            // A request with another host goes through: the options are there, the middleware is not.
            app.MapGet("/", (HttpContext context) => context.Request.Host.Value);
            await app.StartAsync();
            Assert.Equal("evil.example", await app.GetTestClient().GetStringAsync("http://evil.example/"));
        }
    }

    [Fact]
    public async Task AnEmail_IsNotSent_WhenTheHostOfTheRequestIsNotAllowedAfterAll()
    {
        // Options given straight to UseForwardedHeaders: AuthWay cannot see that X-Forwarded-Host replaces the host
        // after the host filtering checked it.
        await using var app = await StartAsync(
            o => o.PublicUrl = null,
            host: b => b.Configuration["AllowedHosts"] = "app.example.com;*.example.org",
            services: s => s.AddSingleton<IStartupFilter, ForwardedHosts>());
        app.Client.BaseAddress = new Uri("http://app.example.com/");
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        var browser = new Browser(app);
        browser.Headers["X-Forwarded-Host"] = "evil.example";

        await browser.SubmitAsync("/account/forgot-password", new() { ["Email"] = "alice@example.com" });
        await Task.Delay(200);
        Assert.Empty(Mail(app).Sent);

        // A host below an allowed one, with a port, as the host filtering matches them.
        browser.Headers["X-Forwarded-Host"] = "shop.example.org:8443";
        await browser.SubmitAsync("/account/forgot-password", new() { ["Email"] = "alice@example.com" });
        Assert.StartsWith("http://shop.example.org:8443/account/reset-password?", (await Mail(app).NextAsync("alice@example.com")).Link);
    }

    [Fact]
    public async Task ThePanel_SaysWhenAnEmailHasNoLink_AndRecordsNothing()
    {
        await using var app = await StartAsync(
            o => o.PublicUrl = null,
            host: b => b.Configuration["AllowedHosts"] = "app.example.com",
            services: s => s.AddSingleton<IStartupFilter, ForwardedHosts>());
        app.Client.BaseAddress = new Uri("http://app.example.com/");
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        var bob = (await app.PostAsync<IdResult>("CreateUser", new { userName = "bob", email = "bob@example.com", emailConfirmed = false })).Id;
        app.Client.DefaultRequestHeaders.Add("X-Forwarded-Host", "evil.example");

        var sent = await app.PostAsync("SendPasswordLink", new { id = alice });
        Assert.Equal(HttpStatusCode.NotImplemented, sent.StatusCode);
        Assert.Contains("AllowedHosts", await sent.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotImplemented, (await app.PostAsync("SendConfirmation", new { id = bob })).StatusCode);
        await Task.Delay(200);
        Assert.Empty(Mail(app).Sent);
        var types = (await app.PostAsync<EventPage>("GetEvents", new { category = "account" })).Items.Select(e => e.Type);
        Assert.DoesNotContain("account.password_link_sent", types);

        // From an allowed host both go out.
        app.Client.DefaultRequestHeaders.Remove("X-Forwarded-Host");
        await app.DoAsync("SendPasswordLink", new { id = alice });
        await app.DoAsync("SendConfirmation", new { id = bob });
        await Mail(app).NextAsync("alice@example.com");
        await Mail(app).NextAsync("bob@example.com");
        // A confirmed address gets no other confirmation, and the panel is told so.
        Assert.Equal(HttpStatusCode.Conflict, (await app.PostAsync("SendConfirmation", new { id = alice })).StatusCode);
    }

    [Fact]
    public async Task AnEmail_IsSent_WithThePublicHostOfAProxy_FromTheAllowedHostsOfForwardedHeaders()
    {
        // The proxy reaches the application at its inner name and passes the public one in X-Forwarded-Host.
        await using var app = await StartAsync(
            o => o.PublicUrl = null,
            host: b => b.Configuration["AllowedHosts"] = "inner.local",
            services: s =>
            {
                s.Configure<ForwardedHeadersOptions>(o =>
                {
                    o.ForwardedHeaders = ForwardedHeaders.XForwardedHost;
                    o.AllowedHosts = ["app.example.com"];
                    o.KnownProxies.Clear();
                    o.KnownIPNetworks.Clear();
                });
                s.AddSingleton<IStartupFilter, ForwardedHostsFromOptions>();
            });
        app.Client.BaseAddress = new Uri("http://inner.local/");
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.CreateUserAsync("bob", "bob@example.com", Password);
        var browser = new Browser(app);
        browser.Headers["X-Forwarded-Host"] = "app.example.com";

        await browser.SubmitAsync("/account/forgot-password", new() { ["Email"] = "alice@example.com" });
        Assert.StartsWith("http://app.example.com/account/reset-password?", (await Mail(app).NextAsync("alice@example.com")).Link);

        // Another host the forwarded headers do not take: the host stays the inner one, which is allowed.
        browser.Headers["X-Forwarded-Host"] = "evil.example";
        await browser.SubmitAsync("/account/forgot-password", new() { ["Email"] = "bob@example.com" });
        Assert.StartsWith("http://inner.local/account/reset-password?", (await Mail(app).NextAsync("bob@example.com")).Link);
    }

    private sealed class ForwardedHostsFromOptions : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.UseForwardedHeaders();
            next(app);
        };
    }

    private sealed class ForwardedHosts : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedHost };
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            app.UseForwardedHeaders(options);
            next(app);
        };
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("*", false)]
    [InlineData(" * ", false)]
    [InlineData("app.example.com;*", false)]
    [InlineData("[::]", false)]
    [InlineData("app.example.com;0.0.0.0", false)]
    [InlineData("app.example.com", true)]
    [InlineData("*.example.com", true)]
    [InlineData("app.example.com; *.example.com", true)]
    public void HostsAreLimited_OnlyWithoutAWildcardForAll(string? allowedHosts, bool limited) =>
        Assert.Equal(limited, LinkAddress.HostsAreLimited(allowedHosts?.Split(';')));

    [Fact]
    public async Task AScopedSender_IsTakenInAScope_AtTheStart()
    {
        // As in Development, where ASP.NET Core checks scopes. Without an address for links the start looks for a sender.
        await using var app = await StartAsync(
            o => o.PublicUrl = null, email: false,
            services: s => s.AddScoped<IEmailSender<AppUser>, Mailbox>(),
            host: b => b.Host.UseDefaultServiceProvider(o => o.ValidateScopes = true));

        Assert.Equal(HttpStatusCode.OK, (await app.Client.GetAsync("/account/login")).StatusCode);
    }

    [Fact]
    public async Task WithoutAnEmailSender_NothingNeedsEmail()
    {
        await using var app = await StartAsync(email: false);

        Assert.DoesNotContain("forgot-password", await app.Client.GetStringAsync("/account/login"));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/account/forgot-password")).StatusCode);
    }

    [Fact]
    public async Task TwoFactor_IsTurnedOn_AskedFor_AndTurnedOff()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", null, Password);
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);
        var key = Key(await browser.TextAsync("/account/two-factor"));
        Assert.Contains("<svg", await browser.TextAsync("/account/two-factor"));

        var wrong = await browser.SubmitAsync("/account/two-factor", new() { ["Code"] = Totp(key), ["CurrentPassword"] = "wrong" });
        Assert.Contains("The password is wrong.", await wrong.Content.ReadAsStringAsync());
        var on = await (await browser.SubmitAsync("/account/two-factor", new() { ["Code"] = Totp(key), ["CurrentPassword"] = Password }))
            .Content.ReadAsStringAsync();
        var codes = Regex.Matches(on, "<li><code>(.+?)</code>").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(10, codes.Length);
        Assert.Equal("alice", await browser.TextAsync("/who"));

        // A code, and a recovery code, which works once.
        var other = new Browser(app);
        var step = await other.SignInAsync("alice", Password);
        Assert.StartsWith("/account/login/two-factor", step.Headers.Location!.OriginalString);
        Assert.Equal("", await other.TextAsync("/who"));
        var failed = await other.SubmitAsync("/account/login/two-factor", new() { ["Code"] = "000000" });
        Assert.Contains("The code is wrong.", await failed.Content.ReadAsStringAsync());
        await other.SubmitAsync("/account/login/two-factor", new() { ["Code"] = Totp(key) });
        Assert.Equal("alice", await other.TextAsync("/who"));
        foreach (var expected in new[] { "alice", "" })
        {
            var third = new Browser(app);
            await third.SignInAsync("alice", Password);
            await third.SubmitAsync("/account/login/two-factor?recovery=true", new() { ["Code"] = codes[0] });
            Assert.Equal(expected, await third.TextAsync("/who"));
        }

        await browser.SubmitAsync("/account/two-factor", new() { ["CurrentPassword"] = Password }, "Disable");
        Assert.Equal("/", (await new Browser(app).SignInAsync("alice", Password)).Headers.Location!.OriginalString);
        Assert.NotEqual(key, Key(await browser.TextAsync("/account/two-factor")));
    }

    [Fact]
    public async Task ARoleThatRequiresTwoFactor_IsNotSignedInWithoutIt_AlsoFromAGroup()
    {
        await using var app = await StartAsync(o => o.RequireTwoFactorFor("Admin"));
        var alice = await app.CreateUserAsync("alice", null, Password);
        var role = await app.CreateRoleAsync("Admin");
        var group = await app.CreateGroupAsync("Office");
        await app.DoAsync("SetGroupRoles", new { id = group, roles = new[] { "Admin" } });
        await app.DoAsync("SetGroupMember", new { id = group, userId = alice, member = true });
        var browser = new Browser(app);

        var step = await browser.SignInAsync("alice", Password);
        var setup = step.Headers.Location!.OriginalString;
        Assert.StartsWith("/account/required-two-factor", setup);
        Assert.Equal("", await browser.TextAsync("/who"));
        Assert.Equal(HttpStatusCode.OK, (await browser.SignInAsync("alice", "wrong")).StatusCode);

        var done = await browser.SubmitAsync(setup, new() { ["Code"] = Totp(Key(await browser.TextAsync(setup))) });
        Assert.Contains("Recovery codes", await done.Content.ReadAsStringAsync());
        Assert.Equal("alice", await browser.TextAsync("/who"));
        // The link is spent, and the user cannot turn it off again.
        Assert.Equal(HttpStatusCode.Redirect, (await new Browser(app).GetAsync(setup)).StatusCode);
        var off = await browser.SubmitAsync("/account/two-factor", new() { ["CurrentPassword"] = Password }, "Disable");
        Assert.Contains("cannot be turned off", await off.Content.ReadAsStringAsync());
        Assert.NotNull(role);
    }

    [Theory]
    [InlineData(600, true)]
    [InlineData(1, false)]
    public async Task WithoutAPassword_AChangeNeedsARecentSignIn(int seconds, bool recent)
    {
        await using var app = await StartAsync(authWay: x => x.Options.ReauthenticationTime = TimeSpan.FromSeconds(seconds));
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);
        await using (var scope = app.App.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            Assert.True((await users.RemovePasswordAsync((await users.FindByIdAsync(alice))!)).Succeeded);
        }
        if (!recent)
            await Task.Delay(TimeSpan.FromSeconds(2.2));

        Assert.Equal(!recent, (await browser.TextAsync("/account/profile")).Contains("You signed in a while ago."));
        var response = await browser.SubmitAsync("/account/profile", new() { ["NewEmail"] = "new@example.com" }, "Email");

        Assert.Equal(!recent, (await response.Content.ReadAsStringAsync()).Contains("Sign in again to confirm it is you."));
        if (recent)
            await Mail(app).NextAsync("new@example.com");
        else
            Assert.DoesNotContain(Mail(app).Sent, m => m.To == "new@example.com");
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(15, false)]
    public async Task WithoutAPassword_ARecentSignInIsNeeded_AlsoWhenThePanelDoesNotAsk(int minutesAgo, bool recent)
    {
        // Zero turns asking off in the panel; nothing else would stop whoever took the session here.
        await using var app = await StartAsync(authWay: x => x.Options.ReauthenticationTime = TimeSpan.Zero);
        await app.CreateUserAsync("alice", "alice@example.com");
        var browser = new Browser(app);
        await browser.GetAsync($"/sign-in-earlier?name=alice&minutes={minutesAgo}");
        Assert.Equal("alice", await browser.TextAsync("/who"));

        Assert.Equal(!recent, (await browser.TextAsync("/account/profile")).Contains("You signed in a while ago."));
        var response = await browser.SubmitAsync("/account/profile", new() { ["NewEmail"] = "new@example.com" }, "Email");

        Assert.Equal(!recent, (await response.Content.ReadAsStringAsync()).Contains("Sign in again to confirm it is you."));
        if (recent)
            await Mail(app).NextAsync("new@example.com");
        else
            Assert.DoesNotContain(Mail(app).Sent, m => m.To == "new@example.com");
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    public async Task ARoleDeletedOrRenamed_ChangesAtOnce_AlsoInTheCookie(string how)
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        var role = await app.CreateRoleAsync("Admin");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin" } });
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);
        Assert.Equal("Admin", await browser.TextAsync("/roles"));

        if (how == "delete")
            await app.DoAsync("DeleteRole", new { id = role });
        else
            await app.DoAsync("RenameRole", new { id = role, name = "Boss" });

        // Without signing anybody out: the security stamps stay.
        Assert.Equal("alice", await browser.TextAsync("/who"));
        Assert.Equal("", await browser.TextAsync("/roles"));
        Assert.Equal(how == "rename" ? "Boss" : "", await browser.TextAsync("/role?name=Boss"));
    }

    [Fact]
    public async Task ARoleTakenAway_EndsAtOnce_AlsoInTheCookie()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.CreateRoleAsync("Admin");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin" } });
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);
        Assert.Equal("Admin", await browser.TextAsync("/roles"));

        await app.DoAsync("SetUserRoles", new { id = alice, roles = Array.Empty<string>() });

        Assert.Equal("", await browser.TextAsync("/roles"));
        Assert.Equal("alice", await browser.TextAsync("/who"));
    }

    [Fact]
    public async Task RoleClaimsOfTheUser_Stay_AlsoWithTheNameOfARoleInTheStore()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.CreateRoleAsync("Admin");
        await app.CreateRoleAsync("Boss");
        await app.CreateRoleAsync("Editor");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin", "Editor" } });
        await using (var scope = app.App.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = (await users.FindByIdAsync(alice))!;
            await users.AddClaimsAsync(user, [new Claim(ClaimTypes.Role, "Admin"), new Claim(ClaimTypes.Role, "Boss")]);
        }
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);

        await app.DoAsync("SetUserRoles", new { id = alice, roles = Array.Empty<string>() });

        // Admin twice in the cookie, from the store and from the claims of the user: only the first goes.
        Assert.Equal("Admin", await browser.TextAsync("/roles"));
        Assert.Equal("Boss", await browser.TextAsync("/role?name=Boss"));
        Assert.Equal("", await browser.TextAsync("/role?name=Editor"));
    }

    [Fact]
    public async Task RolesFromTheApplicationsOwnTransformation_Stay()
    {
        await using var app = await StartAsync(services: s => s.AddScoped<IClaimsTransformation, GivesAdmin>());
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.CreateRoleAsync("Admin");
        await app.CreateRoleAsync("Editor");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin", "Editor" } });
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);

        await app.DoAsync("SetUserRoles", new { id = alice, roles = Array.Empty<string>() });

        Assert.Equal("Admin", await browser.TextAsync("/roles"));
        Assert.Equal("", await browser.TextAsync("/role?name=Editor"));
    }

    [Fact]
    public async Task ARefreshedCookie_NotesTheRolesOfTheStoreToo()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.CreateRoleAsync("Admin");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin" } });
        await using var scope = app.App.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var principal = await scope.ServiceProvider.GetRequiredService<SignInManager<AppUser>>()
            .CreateUserPrincipalAsync((await users.FindByIdAsync(alice))!);
        var context = new SecurityStampRefreshingPrincipalContext { CurrentPrincipal = principal, NewPrincipal = principal };

        await scope.ServiceProvider.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value.OnRefreshingPrincipal!(context);

        Assert.Equal(["Admin"], StoreRoles.Of((ClaimsIdentity)context.NewPrincipal!.Identity!)!);
    }

    [Fact]
    public async Task TheApplicationsOwnOnRefreshingPrincipal_StillRuns_AndTheRolesAreNotedAfterIt()
    {
        var called = 0;
        await using var app = await StartAsync(services: s => s.Configure<SecurityStampValidatorOptions>(o =>
            o.OnRefreshingPrincipal = context =>
            {
                called++;
                // A new principal of its own: the note goes into this one.
                var copy = context.NewPrincipal!.Clone();
                ((ClaimsIdentity)copy.Identity!).AddClaim(new Claim("tenant", "acme"));
                context.NewPrincipal = copy;
                return Task.CompletedTask;
            }));
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.CreateRoleAsync("Admin");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin" } });
        await using var scope = app.App.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var principal = await scope.ServiceProvider.GetRequiredService<SignInManager<AppUser>>()
            .CreateUserPrincipalAsync((await users.FindByIdAsync(alice))!);
        var context = new SecurityStampRefreshingPrincipalContext { CurrentPrincipal = principal, NewPrincipal = principal };

        await scope.ServiceProvider.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value.OnRefreshingPrincipal!(context);

        Assert.Equal(1, called);
        var identity = (ClaimsIdentity)context.NewPrincipal!.Identity!;
        Assert.Equal("acme", identity.FindFirst("tenant")?.Value);
        Assert.Equal(["Admin"], StoreRoles.Of(identity)!);
    }

    [Fact]
    public async Task ARoleTheApplicationsFactoryLeftOut_StaysOut_WhileOneGivenSinceIsAdded()
    {
        await using var app = await StartAsync(
            services: s => s.AddScoped<IUserClaimsPrincipalFactory<AppUser>, LeavesOutHidden>());
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.CreateRoleAsync("Admin");
        await app.CreateRoleAsync("Hidden");
        await app.CreateRoleAsync("Editor");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin", "Hidden" } });
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);

        Assert.Equal("Admin", await browser.TextAsync("/roles"));
        Assert.Equal("", await browser.TextAsync("/role?name=Hidden"));

        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "Admin", "Hidden", "Editor" } });

        Assert.Equal("Editor", await browser.TextAsync("/role?name=Editor"));
        Assert.Equal("", await browser.TextAsync("/role?name=Hidden"));
    }

    [Fact]
    public async Task ARoleRenamedOnlyInTheCase_ChangesAtOnce_AlsoInTheCookie()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", "alice@example.com", Password);
        var role = await app.CreateRoleAsync("admin");
        await app.DoAsync("SetUserRoles", new { id = alice, roles = new[] { "admin" } });
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);
        Assert.Equal("admin", await browser.TextAsync("/role?name=admin"));

        await app.DoAsync("RenameRole", new { id = role, name = "Admin" });

        Assert.Equal("Admin", await browser.TextAsync("/role?name=Admin"));
        Assert.Equal("", await browser.TextAsync("/role?name=admin"));
    }

    /// <summary>The application's own factory, which leaves a role of the store out of the cookie on purpose.</summary>
    private sealed class LeavesOutHidden(
        UserManager<AppUser> users, RoleManager<IdentityRole<Guid>> roles, IOptions<IdentityOptions> options)
        : UserClaimsPrincipalFactory<AppUser, IdentityRole<Guid>>(users, roles, options)
    {
        protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
        {
            var identity = await base.GenerateClaimsAsync(user);
            foreach (var claim in identity.FindAll(c => c.Type == identity.RoleClaimType && c.Value == "Hidden").ToList())
                identity.RemoveClaim(claim);
            return identity;
        }
    }

    /// <summary>The application's own transformation, which gives a role that is in the store too.</summary>
    private sealed class GivesAdmin : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            if (principal.Identity?.IsAuthenticated is not true)
                return Task.FromResult(principal);
            var copy = principal.Clone();
            ((ClaimsIdentity)copy.Identity!).AddClaim(new Claim(ClaimTypes.Role, "Admin"));
            return Task.FromResult(copy);
        }
    }

    [Fact]
    public async Task TheEmailAddress_ChangesWhenTheNewOneIsConfirmed()
    {
        await using var app = await StartAsync();
        var id = await app.CreateUserAsync("alice@example.com", "alice@example.com", Password);
        var browser = new Browser(app);
        await browser.SignInAsync("alice@example.com", Password);

        var wrong = await browser.SubmitAsync("/account/profile", new() { ["NewEmail"] = "new@example.com", ["CurrentPassword"] = "x" }, "Email");
        Assert.Contains("The password is wrong.", await wrong.Content.ReadAsStringAsync());
        await browser.SubmitAsync("/account/profile", new() { ["NewEmail"] = "new@example.com", ["CurrentPassword"] = Password }, "Email");
        var link = new Uri((await Mail(app).NextAsync("new@example.com")).Link).PathAndQuery;
        // For another address the link is not valid.
        var forged = await browser.SubmitAsync(link.Replace("new%40example.com", "evil%40example.com").Replace("new@example.com", "evil@example.com"), []);
        Assert.Contains("no longer valid", await forged.Content.ReadAsStringAsync());
        await browser.SubmitAsync(link, []);

        await using var scope = app.App.Services.CreateAsyncScope();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByIdAsync(id))!;
        Assert.Equal("new@example.com", user.Email);
        Assert.Equal("new@example.com", user.UserName);
    }

    [Fact]
    public async Task ChangingThePassword_KeepsThisSessionAndEndsTheOthers()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", null, Password);
        var here = new Browser(app);
        var there = new Browser(app);
        await here.SignInAsync("alice", Password);
        await there.SignInAsync("alice", Password);

        var changed = await here.SubmitAsync(
            "/account/password",
            new() { ["CurrentPassword"] = Password, ["Password"] = "N3w-Passw0rd!", ["Repeated"] = "N3w-Passw0rd!" });

        Assert.Contains("The password is changed.", await changed.Content.ReadAsStringAsync());
        Assert.Equal("alice", await here.TextAsync("/who"));
        Assert.Equal("", await there.TextAsync("/who"));
    }

    [Fact]
    public async Task Sessions_PersonalData_AndDeletion()
    {
        await using var app = await StartAsync(o => o.AllowDeletion = true);
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        var here = new Browser(app);
        var there = new Browser(app);
        await here.SignInAsync("alice", Password);
        await there.SignInAsync("alice", Password);
        Assert.Contains("This session", await here.TextAsync("/account/sessions"));
        await here.SubmitAsync("/account/sessions", [], "Others");
        Assert.Equal("", await there.TextAsync("/who"));

        var data = await (await here.SubmitAsync("/account/personal-data", [])).Content.ReadAsStringAsync();
        Assert.Contains("alice@example.com", data);
        Assert.DoesNotContain("PasswordHash", data);

        await here.SubmitAsync("/account/personal-data", new() { ["CurrentPassword"] = "wrong", ["Confirmation"] = "alice" }, "Delete");
        Assert.Equal("alice", await here.TextAsync("/who"));
        await here.SubmitAsync("/account/personal-data", new() { ["CurrentPassword"] = Password }, "Delete");
        Assert.Equal("alice", await here.TextAsync("/who"));
        await here.SubmitAsync("/account/personal-data", new() { ["CurrentPassword"] = Password, ["Confirmation"] = "alice" }, "Delete");
        Assert.Equal("", await here.TextAsync("/who"));
        Assert.Equal(HttpStatusCode.OK, (await here.SignInAsync("alice", Password)).StatusCode);
    }

    [Fact]
    public async Task Deletion_IsOffByDefault()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", null, Password);
        var browser = new Browser(app);
        await browser.SignInAsync("alice", Password);

        var response = await browser.SubmitAsync("/account/personal-data", new() { ["CurrentPassword"] = Password }, "Delete");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheFirstAdministrator_IsCreatedOnceWithTheLink()
    {
        await using var app = await StartAsync(o => o.FirstAdminRole = "Admin");
        var token = app.App.Services.GetRequiredService<FirstAdmin>().Token;
        var browser = new Browser(app);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/account/first-admin?token=wrong")).StatusCode);
        var form = new Dictionary<string, string> { ["Email"] = "admin@example.com", ["Password"] = Password, ["Repeated"] = Password };
        var link = $"/account/first-admin?token={token}";

        var weak = await browser.SubmitAsync(link, new(form) { ["Password"] = "weak", ["Repeated"] = "weak" });
        Assert.Contains("The password needs", await weak.Content.ReadAsStringAsync());
        var created = await browser.SubmitAsync(link, form);

        Assert.Contains("The administrator is created.", await created.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(link)).StatusCode);
        await browser.SignInAsync("admin@example.com", Password);
        Assert.Equal("Admin", await browser.TextAsync("/roles"));
    }

    [Fact]
    public async Task ThePanel_CreatesPasswordLinks_AndResetsTwoFactor()
    {
        await using var app = await StartAsync();
        var alice = await app.CreateUserAsync("alice", "alice@example.com");
        var link = (await app.PostAsync<LinkAnswer>("CreatePasswordLink", new { id = alice })).Link;
        var browser = new Browser(app);

        await browser.SubmitAsync(new Uri(link).PathAndQuery, new() { ["Password"] = Password, ["Repeated"] = Password });
        await browser.SignInAsync("alice", Password);
        Assert.Equal("alice", await browser.TextAsync("/who"));

        await app.DoAsync("SendPasswordLink", new { id = alice });
        Assert.Contains("/account/reset-password?", (await Mail(app).NextAsync("alice@example.com")).Link);

        var key = Key(await browser.TextAsync("/account/two-factor"));
        await browser.SubmitAsync("/account/two-factor", new() { ["Code"] = Totp(key), ["CurrentPassword"] = Password });
        await app.DoAsync("ResetTwoFactor", new { id = alice });
        Assert.Equal("/", (await new Browser(app).SignInAsync("alice", Password)).Headers.Location!.OriginalString);
        var types = (await app.PostAsync<EventPage>("GetEvents", new { category = "account" })).Items.Select(e => e.Type).ToArray();
        Assert.Equal("account.two_factor_reset", types[0]);
        Assert.Contains("account.password_link_created", types);
        Assert.Contains("account.password_link_sent", types);
    }

    [Fact]
    public async Task WithoutAccountPages_ThePanelHasNoLinks()
    {
        await using var app = await TestApp.StartAsync();
        var alice = await app.CreateUserAsync("alice");

        Assert.False((await app.PostAsync("CreatePasswordLink", new { id = alice })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task AnExternalLogin_IsRefusedUnlessOffered()
    {
        await using var app = await StartAsync();

        var response = await new Browser(app).SubmitAsync("/account/login", new() { ["provider"] = "Test" }, "External");

        Assert.Contains("Sign-in failed.", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("#1d5fd1")]
    [InlineData("#00ff00")]
    [InlineData("#ffffff")]
    [InlineData("#000000")]
    public void TheColor_IsReadableInBothModes(string color)
    {
        Assert.True(Accent.Contrast(Accent.Parse(Accent.For(color, dark: false)), Accent.Parse("#e6e6e6")) >= 4.5);
        Assert.True(Accent.Contrast(Accent.Parse(Accent.For(color, dark: true)), Accent.Parse("#2b313b")) >= 4.5);
    }

    [Theory]
    [InlineData("/account")]
    [InlineData("/me")]
    public async Task TheOverview_IsAtThePath_AndShowsTheSessions(string path)
    {
        await using var app = await StartAsync(o => o.Path = path);
        await app.CreateUserAsync("alice", null, Password);
        var browser = new Browser(app);
        await browser.SubmitAsync(path + "/login", new() { ["Name"] = "alice", ["Password"] = Password });

        var html = await browser.TextAsync(path);

        Assert.Contains("<h1>alice</h1>", html);
        Assert.Contains("This session", html);
        var font = await browser.GetAsync(path + "/assets/inter-latin-wght-normal.woff2");
        Assert.Equal("font/woff2", font.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Texts_ArePolishForPolishRequests()
    {
        await using var app = await StartAsync();
        Assert.Contains("<h1>Sign in</h1>", await app.Client.GetStringAsync("/account/login"));
        Assert.Contains("<h1>Zaloguj się</h1>", WebUtility.HtmlDecode(await app.Client.GetStringAsync("/account/login?culture=pl")));
    }

    /// <summary>Every text on the pages has a translation.</summary>
    [Fact]
    public void Texts_AreAllTranslated()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(root.FullName, "AuthWay.Account")))
            root = root.Parent!;
        var texts = new AccountTexts(new ServiceCollection().BuildServiceProvider());
        var keys = Directory
            .EnumerateFiles(Path.Combine(root.FullName, "AuthWay.Account"), "*.cs*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cshtml") || f.EndsWith(".cs"))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "(?:T\\[|texts\\[|this\\[|Fail\\(|FailAsync\\()\"([^\"]+)\""))
            .Select(m => m.Groups[1].Value).Distinct().ToArray();
        Assert.True(keys.Length > 50);

        var culture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("pl");
        try
        {
            Assert.DoesNotContain(keys, k => k != "Email" && texts[k] == k);
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    }

    private static Task<TestApp> StartAsync(
        Action<AccountOptions>? account = null, Action<IdentityOptions>? identity = null, bool email = true,
        Action<AuthWayBuilder>? authWay = null, Action<IServiceCollection>? services = null,
        Action<WebApplicationBuilder>? host = null) =>
        TestApp.StartAsync(
            host: host,
            services: s =>
            {
                s.AddIdentityCore<AppUser>(o => identity?.Invoke(o)).AddSignInManager();
                s.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
                if (email)
                {
                    s.AddSingleton<Mailbox>();
                    s.AddSingleton<IEmailSender<AppUser>>(p => p.GetRequiredService<Mailbox>());
                }
                services?.Invoke(s);
            },
            configure: x =>
            {
                x.AddSessions();
                x.AddAccountPages(o =>
                {
                    o.PublicUrl = "https://app.example.com/";
                    account?.Invoke(o);
                });
                authWay?.Invoke(x);
            },
            endpoints: app =>
            {
                app.UseRequestLocalization(o => o.SetDefaultCulture("en").AddSupportedCultures("en", "pl").AddSupportedUICultures("en", "pl"));
                app.MapAuthWayAccount();
                app.MapGet("/who", (HttpContext context) => context.User.Identity?.Name ?? "");
                app.MapGet("/roles", (HttpContext context) => context.User.IsInRole("Admin") ? "Admin" : "");
                app.MapGet("/role", (HttpContext context, string name) => context.User.IsInRole(name) ? name : "");
                // Signed in some minutes ago, as the properties of the cookie say.
                app.MapGet("/sign-in-earlier", async (
                    HttpContext context, string name, int minutes, SignInManager<AppUser> signIn, UserManager<AppUser> users) =>
                {
                    var principal = await signIn.CreateUserPrincipalAsync((await users.FindByNameAsync(name))!);
                    var time = DateTimeOffset.UtcNow.AddMinutes(-minutes).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                    await context.SignInAsync(
                        IdentityConstants.ApplicationScheme, principal, new AuthenticationProperties { Items = { [SignInTime.Key] = time } });
                });
                // What a provider such as Google leaves after the user came back from it.
                app.MapGet("/external", async (HttpContext context, string key) =>
                {
                    var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, key)], "Corp");
                    await context.SignInAsync(
                        IdentityConstants.ExternalScheme, new ClaimsPrincipal(identity),
                        new AuthenticationProperties { Items = { ["LoginProvider"] = "Corp" } });
                });
            });

    private static Mailbox Mail(TestApp app) => app.App.Services.GetRequiredService<Mailbox>();

    private static string Key(string html) =>
        Regex.Match(html, "<code id=\"key\">(.+?)</code>").Groups[1].Value.Replace(" ", "");

    /// <summary>The code an authenticator app shows now.</summary>
    private static string Totp(string key)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(key.Select(c => Convert.ToString(alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        var secret = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        var counter = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        Array.Reverse(counter);
        var hash = HMACSHA1.HashData(secret, counter);
        var offset = hash[^1] & 15;
        var number = ((hash[offset] & 127) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (number % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private sealed record LinkAnswer(string Link);

    private sealed record Message(string To, string Link);

    private sealed class Mailbox : IEmailSender<AppUser>
    {
        public ConcurrentQueue<Message> Sent { get; } = new();

        public Task SendConfirmationLinkAsync(AppUser user, string email, string confirmationLink) => Add(email, confirmationLink);

        public Task SendPasswordResetLinkAsync(AppUser user, string email, string resetLink) => Add(email, resetLink);

        public Task SendPasswordResetCodeAsync(AppUser user, string email, string resetCode) => Add(email, resetCode);

        /// <summary>Sent in the background.</summary>
        public async Task<Message> NextAsync(string to)
        {
            for (var i = 0; i < 100; i++)
            {
                if (Sent.LastOrDefault(m => m.To == to) is { } message)
                    return message;
                await Task.Delay(50);
            }
            throw new TimeoutException($"No email to {to}.");
        }

        private Task Add(string to, string link)
        {
            Sent.Enqueue(new Message(to, WebUtility.HtmlDecode(link)));
            return Task.CompletedTask;
        }
    }

    private sealed class Browser(TestApp app)
    {
        private readonly Dictionary<string, string> _cookies = [];

        /// <summary>Sent with every request, as a proxy would add them.</summary>
        public Dictionary<string, string> Headers { get; } = [];

        public Task<HttpResponseMessage> SignInAsync(string name, string password) =>
            SubmitAsync("/account/login", new() { ["Name"] = name, ["Password"] = password });

        public async Task<string> TextAsync(string url) => await (await GetAsync(url)).Content.ReadAsStringAsync();

        public Task<HttpResponseMessage> GetAsync(string url) => SendAsync(new HttpRequestMessage(HttpMethod.Get, url));

        /// <summary>Opens a page and submits a form of it.</summary>
        public async Task<HttpResponseMessage> SubmitAsync(string url, Dictionary<string, string> form, string? handler = null)
        {
            var html = await TextAsync(url);
            var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"(.+?)\"").Groups[1].Value;
            if (handler is not null)
                url += (url.Contains('?') ? "&" : "?") + "handler=" + handler;
            return await SendAsync(new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>(form) { ["__RequestVerificationToken"] = token }),
            });
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message)
        {
            if (_cookies.Count > 0)
                message.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
            foreach (var (name, value) in Headers)
                message.Headers.Add(name, value);
            var response = await app.Client.SendAsync(message);
            if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
            {
                foreach (var cookie in cookies)
                {
                    var pair = cookie.Split(';')[0].Split('=', 2);
                    if (pair[1].Length == 0)
                        _cookies.Remove(pair[0]);
                    else
                        _cookies[pair[0]] = pair[1];
                }
            }
            return response;
        }
    }
}
