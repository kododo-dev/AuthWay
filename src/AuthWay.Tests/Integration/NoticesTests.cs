using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kododo.AuthWay.Account;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>The emails of the account pages, and "This was not me".</summary>
public class NoticesTests
{
    private const string Password = "Passw0rd!";

    [Fact]
    public async Task ANewDevice_IsReported_AndAKnownOneIsNot()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        var home = new Browser(app);
        Assert.Equal(HttpStatusCode.Redirect, (await home.SignInAsync("alice", Password)).StatusCode);
        home.Forget("Identity.Application");
        await home.SignInAsync("alice", Password);
        // The first sign-in of a new account, and then a known browser.
        await NothingAsync(app);

        await new Browser(app).SignInAsync("alice", Password);

        var mail = await NextAsync(app);
        Assert.Equal(("alice@example.com", "New sign-in to your account"), (mail.To, mail.Subject));
        Assert.StartsWith("https://app.example.com/account/not-me?token=", Link(mail));
    }

    [Fact]
    public async Task AnotherUser_OfTheSameBrowser_IsNew()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.CreateUserAsync("bob", "bob@example.com", Password);
        await new Browser(app).SignInAsync("alice", Password);
        var browser = new Browser(app);
        await browser.SignInAsync("bob", Password);
        browser.Forget("Identity.Application");
        await NothingAsync(app);

        await browser.SignInAsync("alice", Password);

        Assert.Equal("alice@example.com", (await NextAsync(app)).To);
    }

    [Fact]
    public async Task NotMe_EndsTheSessions_AndSendsALink()
    {
        await using var app = await StartAsync();
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        await new Browser(app).SignInAsync("alice", Password);
        var thief = new Browser(app);
        await thief.SignInAsync("alice", Password);
        Assert.Equal("alice", await thief.TextAsync("/who"));
        var url = new Uri(Link(await NextAsync(app))).PathAndQuery;

        // Opening the link changes nothing: programs that check emails open it too.
        var owner = new Browser(app);
        Assert.Contains("Secure the account", await owner.TextAsync(url));
        Assert.Equal("alice", await thief.TextAsync("/who"));

        var page = await (await owner.SubmitAsync(url, [])).Content.ReadAsStringAsync();
        Assert.Contains("We have sent you an email with a link.", page);
        Assert.Equal("", await thief.TextAsync("/who"));
        var mail = await NextAsync(app, skip: 1);
        Assert.Equal("Set a new password", mail.Subject);
        var reset = new Uri(Link(mail)).PathAndQuery;
        Assert.Contains("The password is set", await (await owner.SubmitAsync(
            reset, new() { ["Password"] = "N3w-Passw0rd!", ["Repeated"] = "N3w-Passw0rd!" })).Content.ReadAsStringAsync());
        Assert.Equal("The security of your account changed", (await NextAsync(app, skip: 2)).Subject);

        // Where the password was set is no new device.
        await owner.SignInAsync("alice", "N3w-Passw0rd!");
        Assert.Equal("alice", await owner.TextAsync("/who"));
        await NothingAsync(app, after: 3);
        var events = (await app.PostAsync<JsonElement>("GetEvents", new { page = 1, pageSize = 50 })).GetProperty("items");
        Assert.Contains(events.EnumerateArray(), e => e.GetProperty("type").GetString() == "account.reported");
    }

    [Fact]
    public async Task AfterAChangeOfTheEmail_TheOldAddressIsTold_AndNotMeLocksTheAccount()
    {
        await using var app = await StartAsync();
        var id = await app.CreateUserAsync("alice", "alice@example.com", Password);
        await app.DoAsync("UpdateUser", new { id, userName = "alice", email = "thief@example.com", emailConfirmed = true });

        var mail = await NextAsync(app);
        Assert.Equal("alice@example.com", mail.To);
        Assert.Contains("email address of your account was changed", mail.Html);
        var url = new Uri(Link(mail)).PathAndQuery;
        var page = await (await new Browser(app).SubmitAsync(url, [])).Content.ReadAsStringAsync();

        Assert.Contains("The account is locked", page);
        Assert.True((await app.PostAsync<JsonElement>("GetUser", new { id })).GetProperty("user").GetProperty("locked").GetBoolean());
        await NothingAsync(app, after: 1);
    }

    [Fact]
    public async Task AWrongLink_DoesNothing()
    {
        await using var app = await StartAsync();

        Assert.Contains("This link is no longer valid.", await new Browser(app).TextAsync("/account/not-me?token=abc"));
        Assert.Contains("This link is no longer valid.", await new Browser(app).TextAsync("/account/not-me"));
    }

    [Fact]
    public async Task WithoutPublicUrl_TheEmailHasNoLink()
    {
        await using var app = await StartAsync(o => o.PublicUrl = null);
        await app.CreateUserAsync("alice", "alice@example.com", Password);
        await new Browser(app).SignInAsync("alice", Password);
        await new Browser(app).SignInAsync("alice", Password);

        Assert.DoesNotContain("<a ", (await NextAsync(app)).Html);
    }

    [Fact]
    public async Task NothingIsSent_WhenTurnedOff_OrToAnAddressNotConfirmed()
    {
        await using var off = await StartAsync(o => o.SecurityEmails = false);
        await off.CreateUserAsync("alice", "alice@example.com", Password);
        await new Browser(off).SignInAsync("alice", Password);
        await new Browser(off).SignInAsync("alice", Password);
        await NothingAsync(off);

        await using var app = await StartAsync();
        await app.DoAsync("CreateUser", new { userName = "bob", email = "bob@example.com", emailConfirmed = false, password = Password });
        await new Browser(app).SignInAsync("bob", Password);
        await new Browser(app).SignInAsync("bob", Password);
        await NothingAsync(app);
    }

    [Fact]
    public async Task ANewUser_GetsAnInvitation()
    {
        await using var app = await StartAsync();
        var id = await app.CreateUserAsync("alice", "alice@example.com");
        await app.DoAsync("SendPasswordLink", new { id });

        var mail = await NextAsync(app);
        Assert.StartsWith("Your account in", mail.Subject);
        Assert.StartsWith("https://app.example.com/account/reset-password?", Link(mail));
    }

    private static Task<TestApp> StartAsync(Action<AccountOptions>? account = null) => TestApp.StartAsync(
        services: s =>
        {
            s.AddIdentityCore<AppUser>().AddSignInManager();
            s.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
            s.AddSingleton<Mailbox>();
            s.AddSingleton<IEmailSender>(p => p.GetRequiredService<Mailbox>());
        },
        configure: x =>
        {
            x.AddSessions();
            x.AddAccountPages(o =>
            {
                o.PublicUrl = "https://app.example.com";
                account?.Invoke(o);
            });
        },
        endpoints: app =>
        {
            app.MapAuthWayAccount();
            app.MapGet("/who", (Microsoft.AspNetCore.Http.HttpContext context) => context.User.Identity?.Name ?? "");
        });

    private static string Link(Mail mail) => WebUtility.HtmlDecode(Regex.Match(mail.Html, "<a href=\"(.+?)\"").Groups[1].Value);

    private static ConcurrentQueue<Mail> Sent(TestApp app) => app.App.Services.GetRequiredService<Mailbox>().Sent;

    /// <summary>Sent in the background.</summary>
    private static async Task<Mail> NextAsync(TestApp app, int skip = 0)
    {
        for (var i = 0; i < 200; i++)
        {
            if (Sent(app).Skip(skip).FirstOrDefault() is { } mail)
                return mail;
            await Task.Delay(50);
        }
        throw new TimeoutException("No email.");
    }

    private static async Task NothingAsync(TestApp app, int after = 0)
    {
        await Task.Delay(700);
        Assert.Equal(after, Sent(app).Count);
    }

    private sealed record Mail(string To, string Subject, string Html);

    private sealed class Mailbox : IEmailSender
    {
        public ConcurrentQueue<Mail> Sent { get; } = new();

        public Task SendEmailAsync(string email, string subject, string htmlMessage)
        {
            Sent.Enqueue(new Mail(email, subject, htmlMessage));
            return Task.CompletedTask;
        }
    }

    private sealed class Browser(TestApp app)
    {
        private readonly Dictionary<string, string> _cookies = [];

        public void Forget(string part)
        {
            foreach (var name in _cookies.Keys.Where(k => k.Contains(part)).ToList())
                _cookies.Remove(name);
        }

        public Task<HttpResponseMessage> SignInAsync(string name, string password) =>
            SubmitAsync("/account/login", new() { ["Name"] = name, ["Password"] = password });

        public async Task<string> TextAsync(string url) =>
            await (await SendAsync(new HttpRequestMessage(HttpMethod.Get, url))).Content.ReadAsStringAsync();

        public async Task<HttpResponseMessage> SubmitAsync(string url, Dictionary<string, string> form)
        {
            var token = Regex.Match(await TextAsync(url), "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"(.+?)\"").Groups[1].Value;
            return await SendAsync(new HttpRequestMessage(HttpMethod.Post, url)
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
