using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Events;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kododo.AuthWay.Account;

/// <summary>What an email was about, in its link "This was not me".</summary>
/// <param name="Email">Where the email went.</param>
/// <param name="Device">Where the user signed in.</param>
internal sealed record Notice(string UserId, string Email, string Type, DateTimeOffset Time, string? Device);

/// <summary>The links in the emails: whoever has one got the email.</summary>
internal sealed class NoticeLinks(IDataProtectionProvider protection, AccountOptions options)
{
    private static readonly TimeSpan ValidFor = TimeSpan.FromDays(7);

    private ITimeLimitedDataProtector Protector =>
        protection.CreateProtector("Kododo.AuthWay.Account.Notice", "v1").ToTimeLimitedDataProtector();

    /// <summary>
    /// Only to an address from the code: whoever signs in with a stolen password also chooses the host of the request.
    /// </summary>
    public string? Create(Notice notice) => options.PublicUrl is { } root
        ? QueryHelpers.AddQueryString($"{root}{options.Path}/not-me", "token", Protector.Protect(JsonSerializer.Serialize(notice), ValidFor))
        : null;

    public Notice? Open(string? token)
    {
        try
        {
            return string.IsNullOrEmpty(token) ? null : JsonSerializer.Deserialize<Notice>(Protector.Unprotect(token));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>
/// The users a browser has signed in, in a cookie. It is for one security stamp, so after a change of the password
/// other browsers are new again.
/// </summary>
internal sealed class KnownDevices(IDataProtectionProvider protection)
{
    public const string CookieName = ".AuthWay.Device";

    private const int MaxUsers = 5;

    private IDataProtector Protector => protection.CreateProtector("Kododo.AuthWay.Account.Device", "v1");

    /// <summary>Remembers the browser, and says whether it was known before.</summary>
    public bool Remember(HttpContext context, string userId, string? stamp)
    {
        var users = Read(context);
        var known = users.Any(u => u.Id == userId && u.Stamp == (stamp ?? ""));
        if (known || context.Response.HasStarted)
            return known;
        users.RemoveAll(u => u.Id == userId);
        users.Insert(0, new Entry(userId, stamp ?? ""));
        context.Response.Cookies.Append(
            CookieName,
            Protector.Protect(JsonSerializer.Serialize(users.Take(MaxUsers))),
            new CookieOptions
            {
                HttpOnly = true,
                IsEssential = true,
                MaxAge = TimeSpan.FromDays(365),
                Path = context.Request.PathBase.HasValue ? context.Request.PathBase.Value : "/",
                SameSite = SameSiteMode.Lax,
                Secure = context.Request.IsHttps,
            });
        return false;
    }

    private List<Entry> Read(HttpContext context)
    {
        try
        {
            return context.Request.Cookies[CookieName] is { Length: > 0 } value
                ? JsonSerializer.Deserialize<List<Entry>>(Protector.Unprotect(value)) ?? []
                : [];
        }
        catch (CryptographicException)
        {
            return [];
        }
    }

    private sealed record Entry(string Id, string Stamp);
}

internal sealed class AccountNotices<TUser, TKey>(
    IServiceScopeFactory scopes,
    IHttpContextAccessor http,
    IAccessReader access,
    ClientDetails client,
    KnownDevices devices,
    NoticeLinks links,
    AccountOptions options,
    AuthWayOptions authWay,
    AccountTexts texts,
    ILogger<AccountNotices<TUser, TKey>> logger) : IAccountNotices
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    public void SignedIn(HttpContext context, string userId, string? securityStamp, bool isNew)
    {
        if (!options.SecurityEmails || devices.Remember(context, userId, securityStamp) || !isNew)
            return;
        var device = Device.Of(client.UserAgent(context)) ?? texts["Unknown device"];
        var address = client.IpAddress(context);
        var time = DateTimeOffset.UtcNow;
        InBackground(userId, async (scope, mailer, email) =>
        {
            if (await IsFirstAsync(scope, userId))
                return;
            var link = links.Create(new Notice(userId, email, SecurityEventTypes.SignedIn, time, device));
            await mailer.SendAsync(email, new AccountMail(
                texts["New sign-in to your account"],
                texts["Someone signed in to your account:"],
                device,
                string.Join(", ", new[] { address, When(time) }.OfType<string>()),
                texts["This was not me"],
                link,
                link is null ? texts["If this was you, do nothing. Otherwise sign in and change the password."] : texts["If this was you, do nothing."]));
        });
    }

    public void Happened(string type, string userId)
    {
        // The old address hears about a change of the address.
        if (options.SecurityEmails && type != SecurityEventTypes.EmailChanged && What(type) is { } what)
            Tell(type, userId, what, null);
    }

    public void EmailChanged(string userId, string oldEmail)
    {
        if (options.SecurityEmails)
            Tell(SecurityEventTypes.EmailChanged, userId, What(SecurityEventTypes.EmailChanged)!, oldEmail);
    }

    private void Tell(string type, string userId, string what, string? to)
    {
        var actor = http.HttpContext is { } context ? access.FindUser(context.User) : null;
        var by = actor is { } someone && someone.UserId != userId ? someone.Identity.Name : null;
        var time = DateTimeOffset.UtcNow;
        InBackground(
            userId,
            async (_, mailer, email) => await mailer.SendAsync(email, new AccountMail(
                texts["The security of your account changed"],
                by is null ? what : $"{what} {texts["It was done by {0}.", by]}",
                When(time),
                null,
                texts["This should not have happened"],
                links.Create(new Notice(userId, email, type, time, null)),
                texts["We write about every change of the password, email, passkeys, external logins and second factor."])),
            to);
    }

    private string? What(string type) => type switch
    {
        SecurityEventTypes.PasswordChanged or SecurityEventTypes.PasswordReset => texts["The password of your account was changed."],
        SecurityEventTypes.PasswordAdded => texts["A password was set on your account."],
        SecurityEventTypes.PasswordRemoved => texts["The password of your account was removed."],
        SecurityEventTypes.EmailChanged => texts["The email address of your account was changed."],
        SecurityEventTypes.TwoFactorEnabled => texts["The second factor of your account was turned on."],
        SecurityEventTypes.TwoFactorDisabled or SecurityEventTypes.TwoFactorReset => texts["The second factor of your account was turned off."],
        SecurityEventTypes.PasskeyAdded => texts["A passkey was added to your account."],
        SecurityEventTypes.PasskeyRemoved => texts["A passkey was removed from your account."],
        SecurityEventTypes.LoginAdded => texts["An external login was added to your account."],
        SecurityEventTypes.LoginRemoved => texts["An external login was removed from your account."],
        _ => null,
    };

    /// <summary>The first sign-in of a new account is expected.</summary>
    private async Task<bool> IsFirstAsync(IServiceProvider scope, string userId)
    {
        if (!authWay.RecordSecurityEvents || scope.GetService<AuthWayDbContext<TKey>>() is not { } db)
            return false;
        var events = db.SecurityEvents.AsNoTracking().Where(e => e.UserId == userId);
        return await events.AnyAsync(e => e.Type == SecurityEventTypes.UserCreated)
            && await events.CountAsync(e => e.Type == SecurityEventTypes.SignedIn) <= 1;
    }

    private static string When(DateTimeOffset time) => time.UtcDateTime.ToString("f", CultureInfo.CurrentCulture) + " (UTC)";

    /// <summary>Not awaited: an email must not hold up or fail what it is about. Only to a confirmed address.</summary>
    private void InBackground(string userId, Func<IServiceProvider, AccountMailer, string, Task> send, string? to = null) =>
        _ = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var mailer = scope.ServiceProvider.GetRequiredService<AccountMailer>();
                if (!mailer.CanSend || !Keys<TKey>.TryParse(userId, out _))
                    return;
                if (to is null)
                {
                    var users = scope.ServiceProvider.GetRequiredService<UserManager<TUser>>();
                    if (await users.FindByIdAsync(userId) is not { EmailConfirmed: true, Email: { Length: > 0 } email })
                        return;
                    to = email;
                }
                await send(scope.ServiceProvider, mailer, to);
            }
            catch (Exception e)
            {
                logger.LogError(e, "The user {User} did not get an email about the security of the account.", userId);
            }
        });
}
