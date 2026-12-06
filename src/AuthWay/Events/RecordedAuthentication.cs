using System.Globalization;
using System.Security.Claims;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Identity;
using Kododo.AuthWay.Sessions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay.Events;

/// <summary>
/// Records signing in and out with Identity's cookie and bearer tokens. Here, and not in the SignInManager, because
/// every way of signing in ends here, whatever the application customized. For the same reason it also ends the time
/// in which an administrator acts as another user.
/// </summary>
internal sealed class RecordedAuthentication(
    IAuthenticationService inner,
    IAuthenticationSchemeProvider schemes,
    IAccessReader access,
    ISecurityEvents events,
    IEnumerable<IAccountNotices> notices,
    IEnumerable<ISessionEnd> ends,
    IOptions<IdentityOptions> identity) : IAuthenticationService
{
    public async Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
    {
        var result = await inner.AuthenticateAsync(context, scheme);
        if (!result.Succeeded || !ImpersonationTicket.Is(result.Properties))
            return result;
        var impersonator = context.RequestServices.GetRequiredService<IImpersonator>();
        return await impersonator.CheckAsync(result.Principal, result.Properties!) is { } principal
            ? AuthenticateResult.Success(new AuthenticationTicket(principal, result.Properties, result.Ticket.AuthenticationScheme))
            : AuthenticateResult.Fail("The time to act as another user is over.");
    }

    public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
        inner.ChallengeAsync(context, scheme, properties);

    public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
        inner.ForbidAsync(context, scheme, properties);

    public async Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
    {
        // The same user again is the cookie being refreshed, e.g. after a change of the password.
        var before = access.FindUser(context.User)?.UserId;
        scheme ??= (await schemes.GetDefaultSignInSchemeAsync())?.Name;
        if (IsIdentity(scheme))
        {
            // A refreshed cookie keeps its properties; IssuedUtc would move with every renewal.
            properties ??= new AuthenticationProperties();
            properties.Items.TryAdd(SignInTime.Key, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
            await StoreRoles.NoteAsync(principal, access);
        }
        var replaced = scheme == IdentityConstants.ApplicationScheme ? await SetSessionIdAsync(context, principal, properties!) : null;
        await inner.SignInAsync(context, scheme, principal, properties);
        if (replaced is not null)
            await EndAsync(replaced);

        if (IsIdentity(scheme))
            ReauthenticationCookie.Delete(context);
        if (!IsIdentity(scheme) || ImpersonationTicket.Is(properties) || ImpersonationTicket.IsEnding(context)
            || access.FindUser(principal) is not { } user)
            return;
        var isNew = user.UserId != before;
        if (isNew)
            await events.RecordAsync(new SecurityEvent(
                SecurityEventTypes.SignedIn, user.UserId, user.Identity.Name,
                principal.FindFirst(ClaimTypes.AuthenticationMethod)?.Value is { } method
                    ? new Dictionary<string, string?> { ["method"] = method }
                    : null));
        if (scheme == IdentityConstants.ApplicationScheme)
            notices.FirstOrDefault()?.SignedIn(
                context, user.UserId, principal.FindFirst(identity.Value.ClaimsIdentity.SecurityStampClaimType)?.Value, isNew);
    }

    public async Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
    {
        var user = access.FindUser(context.User);
        scheme ??= (await schemes.GetDefaultSignOutSchemeAsync())?.Name;
        var session = scheme == IdentityConstants.ApplicationScheme
            ? SessionId.Of((await inner.AuthenticateAsync(context, scheme)).Properties)
            : null;
        await inner.SignOutAsync(context, scheme, properties);

        if (session is not null)
            await EndAsync(session);
        if (IsIdentity(scheme))
            ReauthenticationCookie.Delete(context);
        if (IsIdentity(scheme) && !ImpersonationTicket.IsEnding(context) && user is { } signedOut)
            await events.RecordAsync(new SecurityEvent(SecurityEventTypes.SignedOut, signedOut.UserId, signedOut.Identity.Name));
    }

    /// <summary>The same user keeps the id of the session; another one gets a new one.</summary>
    /// <returns>The session that ends with this.</returns>
    private async Task<string?> SetSessionIdAsync(HttpContext context, ClaimsPrincipal principal, AuthenticationProperties properties)
    {
        // The administrator comes back, so nothing ends.
        if (ImpersonationTicket.Is(properties) || ImpersonationTicket.IsEnding(context))
            return null;
        var old = await inner.AuthenticateAsync(context, IdentityConstants.ApplicationScheme);
        var session = SessionId.Of(old.Properties);
        if (old.Succeeded && !ImpersonationTicket.Is(old.Properties)
            && access.FindUser(old.Principal)?.UserId is { } before && before == access.FindUser(principal)?.UserId)
        {
            properties.Items[SessionId.Key] = session ?? Guid.NewGuid().ToString("N");
            return null;
        }
        properties.Items[SessionId.Key] = Guid.NewGuid().ToString("N");
        return session;
    }

    private async Task EndAsync(string session)
    {
        foreach (var end in ends)
            await end.EndAsync([session]);
    }

    private static bool IsIdentity(string? scheme) =>
        scheme == IdentityConstants.ApplicationScheme || scheme == IdentityConstants.BearerScheme;
}

/// <summary>When the user last proved who they are, in the properties of the ticket.</summary>
internal static class SignInTime
{
    public const string Key = ".authway.signed_in";

    public static DateTimeOffset? Of(AuthenticationProperties properties) =>
        properties.Items.TryGetValue(Key, out var text) && long.TryParse(text, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : properties.IssuedUtc;
}
