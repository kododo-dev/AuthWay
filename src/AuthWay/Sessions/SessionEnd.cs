using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.Sessions;

/// <summary>Tells other applications that users signed out; registered only with the server. Never throws.</summary>
internal interface ISessionEnd
{
    Task EndAsync(IReadOnlyCollection<string> sessions);

    Task EndAllAsync(string userId, string? except);
}

/// <summary>The id of a session that other applications know, in the properties of the ticket; from signing in to signing out.</summary>
internal static class SessionId
{
    public const string Key = ".authway.sid";

    /// <summary>While an administrator acts as another user, the one of the administrator.</summary>
    public const string Actor = ".authway.actor_sid";

    public static string? Of(AuthenticationProperties? properties) => Read(properties, Key) ?? Read(properties, Actor);

    public static async Task<string?> CurrentAsync(HttpContext? context)
    {
        if (context is null
            || await context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(IdentityConstants.ApplicationScheme) is null)
            return null;
        return Of((await context.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Properties);
    }

    private static string? Read(AuthenticationProperties? properties, string key) =>
        properties is not null && properties.Items.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value) ? value : null;
}
