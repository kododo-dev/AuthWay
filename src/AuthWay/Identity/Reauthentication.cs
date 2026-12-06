using System.Globalization;
using System.Security.Cryptography;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Sessions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kododo.AuthWay.Identity;

/// <summary>Asks the signed-in user once more who they are, before something important.</summary>
internal interface IReauthentication
{
    /// <summary>The ways the user may confirm, or <c>null</c> when they need not: confirmed lately, or no way to.</summary>
    Task<ConfirmationMethods?> GetNeededAsync();

    Task<string> GetPasskeyRequestAsync();

    /// <summary>With a password or the answer of a passkey.</summary>
    Task<bool> ConfirmAsync(string? password, string? credential);
}

internal sealed record ConfirmationMethods(bool Password, bool Passkey);

internal static class ReauthenticationCookie
{
    public const string Name = ".AuthWay.Confirmed";

    public static CookieOptions Options(HttpContext context) => new()
    {
        HttpOnly = true,
        IsEssential = true,
        SameSite = SameSiteMode.Strict,
        Secure = context.Request.IsHttps,
        Path = context.Request.PathBase.HasValue ? context.Request.PathBase.Value : "/",
    };

    public static void Delete(HttpContext context)
    {
        if (context.Request.Cookies.ContainsKey(Name))
            context.Response.Cookies.Delete(Name, Options(context));
    }
}

/// <summary>
/// Keeps the confirmation in a protected cookie that is good for one user, one security stamp and, with sessions on
/// the server, one session.
/// </summary>
internal sealed class Reauthentication<TUser, TKey>(
    UserManager<TUser> users,
    IServiceProvider services,
    IHttpContextAccessor http,
    IAccessReader access,
    AuthWayOptions options,
    IDataProtectionProvider protection,
    ILogger<Reauthentication<TUser, TKey>> logger) : IReauthentication
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    private SignInManager<TUser>? SignIn => services.GetService<SignInManager<TUser>>();

    private IDataProtector Protector => protection.CreateProtector("Kododo.AuthWay.Reauthentication", "v1");

    public async Task<ConfirmationMethods?> GetNeededAsync()
    {
        if (options.ReauthenticationTime <= TimeSpan.Zero || SignIn is null || await FindAsync() is not { } user)
            return null;
        var methods = await MethodsAsync(user);
        return methods is { Password: false, Passkey: false } || await IsConfirmedAsync(user) ? null : methods;
    }

    public async Task<string> GetPasskeyRequestAsync() =>
        SignIn is { } signIn && await FindAsync() is { } user && (await MethodsAsync(user)).Passkey
            ? await signIn.MakePasskeyRequestOptionsAsync(user)
            : throw new DirectoryException(DirectoryError.NotSupported, "You have no passkey.");

    public async Task<bool> ConfirmAsync(string? password, string? credential)
    {
        if (SignIn is not { } signIn || await FindAsync() is not { } user)
            return false;
        var methods = await MethodsAsync(user);
        var confirmed = credential is null
            ? methods.Password && (await signIn.CheckPasswordSignInAsync(user, password ?? "", lockoutOnFailure: true)).Succeeded
            : methods.Passkey && await CheckPasskeyAsync(signIn, user, credential);
        if (!confirmed)
            return false;

        var context = http.HttpContext!;
        var cookie = ReauthenticationCookie.Options(context);
        cookie.MaxAge = options.ReauthenticationTime;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        context.Response.Cookies.Append(ReauthenticationCookie.Name, Protector.Protect($"{now}\n{await OwnerAsync(user)}"), cookie);
        return true;
    }

    private async Task<bool> CheckPasskeyAsync(SignInManager<TUser> signIn, TUser user, string credential)
    {
        try
        {
            if (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
                return false;
            var assertion = await signIn.PerformPasskeyAssertionAsync(credential);
            return assertion.Succeeded && assertion.User.Id.Equals(user.Id)
                && (await users.AddOrUpdatePasskeyAsync(assertion.User, assertion.Passkey)).Succeeded;
        }
        catch (InvalidOperationException e)
        {
            // Sent without asking for the options first.
            logger.LogDebug(e, "A passkey was sent without a request for it.");
            return false;
        }
    }

    private async Task<bool> IsConfirmedAsync(TUser user)
    {
        if (http.HttpContext!.Request.Cookies[ReauthenticationCookie.Name] is not { Length: > 0 } cookie)
            return false;
        try
        {
            var parts = Protector.Unprotect(cookie).Split('\n', 2);
            var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(long.Parse(parts[0], CultureInfo.InvariantCulture));
            return age < options.ReauthenticationTime && parts[1] == await OwnerAsync(user);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private async Task<string> OwnerAsync(TUser user) => string.Join(
        '\n',
        Keys<TKey>.Format(user.Id),
        users.SupportsUserSecurityStamp ? await users.GetSecurityStampAsync(user) : "",
        SessionItems.GetCurrent(http.HttpContext)?.ToString());

    private async Task<ConfirmationMethods> MethodsAsync(TUser user) => new(
        users.SupportsUserPassword && await users.HasPasswordAsync(user),
        options.PasskeysEnabled && users.SupportsUserPasskey && users.Options.Stores.SchemaVersion >= IdentitySchemaVersions.Version3
        && (await users.GetPasskeysAsync(user)).Count > 0);

    private async Task<TUser?> FindAsync() =>
        http.HttpContext is { } context && access.FindUser(context.User) is { } found
            ? await users.FindByIdAsync(found.UserId)
            : null;
}
