using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Kododo.AuthWay;

/// <summary>An administrator looking at the application as another user.</summary>
/// <param name="ActorId">The id of the administrator.</param>
/// <param name="ActorName">The user name of the administrator.</param>
/// <param name="EndsAt">When it ends by itself.</param>
public sealed record Impersonation(string ActorId, string? ActorName, DateTimeOffset EndsAt);

/// <summary>Extension methods for knowing when an administrator acts as another user.</summary>
public static class ImpersonationExtensions
{
    internal const string ActorIdClaim = "authway:actor_id";
    internal const string ActorNameClaim = "authway:actor_name";
    internal const string EndsClaim = "authway:impersonation_ends";

    /// <summary>
    /// The administrator who acts as the user, or <c>null</c> when the user is there in person. Use it to refuse what
    /// only the user may do, e.g. payments.
    /// </summary>
    public static Impersonation? GetImpersonation(this ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.FindFirst(ActorIdClaim) is { } actor
            && long.TryParse(user.FindFirst(EndsClaim)?.Value, CultureInfo.InvariantCulture, out var ends)
                ? new Impersonation(actor.Value, user.FindFirst(ActorNameClaim)?.Value, DateTimeOffset.FromUnixTimeSeconds(ends))
                : null;
    }

    /// <inheritdoc cref="GetImpersonation(ClaimsPrincipal)"/>
    public static Impersonation? GetImpersonation(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.User.GetImpersonation();
    }
}
