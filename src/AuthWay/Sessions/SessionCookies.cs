using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay.Sessions;

/// <summary>Puts the session store behind Identity's application cookie.</summary>
internal sealed class SessionCookies<TKey>(
    SessionStore<TKey> store,
    IDataProtectionProvider protection,
    IHttpContextAccessor http,
    ILogger<SessionCookies<TKey>> logger) : IPostConfigureOptions<CookieAuthenticationOptions>
{
    public void PostConfigure(string? name, CookieAuthenticationOptions options)
    {
        if (name != IdentityConstants.ApplicationScheme)
            return;
        if (options.SessionStore is not null)
        {
            logger.LogWarning("The application has a session store of its own; AuthWay does not keep the sessions.");
            return;
        }

        // The framework's own defaults, in case they come after this; it does not set them twice.
        new PostConfigureCookieAuthenticationOptions(protection).PostConfigure(name, options);
        options.SessionStore = store;
        options.TicketDataFormat = new SessionTicketFormat(options.TicketDataFormat, http);
    }
}

/// <summary>
/// Writes the new key of a session into the cookie when the store changed it. The cookie handler cannot: it keeps the
/// key of the session that another user signs in over.
/// </summary>
internal sealed class SessionTicketFormat(ISecureDataFormat<AuthenticationTicket> inner, IHttpContextAccessor http)
    : ISecureDataFormat<AuthenticationTicket>
{
    // CookieAuthenticationHandler's, private there.
    private const string SessionIdClaim = "Microsoft.AspNetCore.Authentication.Cookies-SessionId";

    public string Protect(AuthenticationTicket data) => inner.Protect(Rekey(data));

    public string Protect(AuthenticationTicket data, string? purpose) => inner.Protect(Rekey(data), purpose);

    public AuthenticationTicket? Unprotect(string? protectedText) => inner.Unprotect(protectedText);

    public AuthenticationTicket? Unprotect(string? protectedText, string? purpose) => inner.Unprotect(protectedText, purpose);

    private AuthenticationTicket Rekey(AuthenticationTicket ticket)
    {
        if (ticket.Principal.FindFirst(SessionIdClaim) is not { } claim
            || SessionItems.GetNewKey(http.HttpContext, claim.Value) is not { } key)
            return ticket;

        var identity = new ClaimsIdentity(
            [new Claim(SessionIdClaim, key, ClaimValueTypes.String, claim.Issuer)], ticket.Principal.Identity?.AuthenticationType);
        return new AuthenticationTicket(new ClaimsPrincipal(identity), ticket.Properties, ticket.AuthenticationScheme);
    }
}
