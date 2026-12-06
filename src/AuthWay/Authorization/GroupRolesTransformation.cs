using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kododo.AuthWay.Authorization;

/// <summary>
/// Adds the roles of the user's groups as role claims, so that <c>[Authorize(Roles = "...")]</c> and <c>IsInRole</c>
/// know them. Identity's own cookie (and its bearer tokens), as AuthWay signed it in, also gets the roles the user got
/// since and loses those of the role store the user no longer has, also those deleted or renamed since: the cookie
/// keeps the roles of the sign-in until Identity reads the user again, up to 30 minutes later. Only the roles Identity
/// took from the role store then (<see cref="StoreRoles"/>) are taken away; role claims of the user in the store, of
/// the application's own transformation or of other schemes, such as tokens with fewer roles, stay. The principal is
/// copied: the claims must not end up in the cookie. Once for each principal in a request, which may authenticate
/// more than once.
/// </summary>
internal sealed class GroupRolesTransformation(
    IAccessReader access, IClaimsTransformation? inner, IHttpContextAccessor? http = null) : IClaimsTransformation
{
    private static readonly object DoneKey = new();

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        var items = http?.HttpContext?.Items;
        var done = items?[DoneKey] as Dictionary<ClaimsPrincipal, ClaimsPrincipal>;
        if (done?.TryGetValue(principal, out var known) is true)
            return known;
        var transformed = await TransformOnceAsync(principal);
        if (items is not null)
        {
            done ??= new Dictionary<ClaimsPrincipal, ClaimsPrincipal>(ReferenceEqualityComparer.Instance);
            done[principal] = transformed;
            items[DoneKey] = done;
        }
        return transformed;
    }

    private async Task<ClaimsPrincipal> TransformOnceAsync(ClaimsPrincipal principal)
    {
        if (inner is not null)
            principal = await inner.TransformAsync(principal);

        if (access.FindUser(principal) is not { } found)
            return principal;

        var type = found.Identity.RoleClaimType;
        var current = await access.GetAsync(found.UserId, CancellationToken.None);
        // Ordinal, as IsInRole compares: a role renamed from admin to Admin must change in the cookie at once.
        var held = current.Roles.Select(r => r.Role).ToHashSet(StringComparer.Ordinal);
        string[] added, taken;
        if (found.Identity.AuthenticationType != IdentityConstants.ApplicationScheme)
        {
            // A token of another scheme says which roles it gives; the groups add to them, as they always did.
            added = current.GroupRoles;
            taken = [];
        }
        else if (StoreRoles.Of(found.Identity) is { } issued)
        {
            // Of the roles of the user only those not noted then, given or renamed since: one renamed is in the cookie
            // under the old name. A role noted then and not in the cookie was left out by the application's own
            // principal factory or OnRefreshingPrincipal, and stays out.
            var noted = issued.ToHashSet(StringComparer.Ordinal);
            added = [.. current.GroupRoles, .. current.Roles.Where(r => r.GroupId is null && !noted.Contains(r.Role)).Select(r => r.Role)];
            taken = [.. issued.Where(r => !held.Contains(r))];
        }
        else
        {
            // A cookie signed in before AuthWay noted the roles: only names AuthWay itself deleted or renamed.
            added = current.GroupRoles;
            taken = [.. found.Identity.FindAll(type).Select(c => c.Value).Where(r => !held.Contains(r) && access.WasRole(r))];
        }
        var claimed = found.Identity.FindAll(type).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        added = [.. added.Distinct(StringComparer.Ordinal).Where(r => !claimed.Contains(r))];
        taken = [.. taken.Distinct(StringComparer.Ordinal).Where(claimed.Contains)];
        if (added.Length == 0 && taken.Length == 0)
            return principal;

        var copy = principal.Clone();
        var identity = access.FindUser(copy)!.Value.Identity;
        // One claim for each: Identity put one there, another one of the same name is the application's.
        foreach (var role in taken)
            if (identity.FindFirst(c => c.Type == type && string.Equals(c.Value, role, StringComparison.Ordinal)) is { } claim)
                identity.RemoveClaim(claim);
        identity.AddClaims(added.Select(r => new Claim(type, r)));
        return copy;
    }
}

/// <summary>
/// The roles Identity took from the role store for the cookie, noted in the cookie when it is signed in or refreshed,
/// so that only these are taken away when the user no longer has them.
/// </summary>
internal static class StoreRoles
{
    public const string ClaimType = "authway_store_roles";

    /// <summary>Notes the roles in the identity of the user; replaces an earlier note.</summary>
    public static async Task NoteAsync(ClaimsPrincipal principal, IAccessReader access)
    {
        if (access.FindUser(principal) is not { } found || found.Identity.AuthenticationType != IdentityConstants.ApplicationScheme)
            return;
        var roles = await access.LoadUserRolesAsync(found.UserId, CancellationToken.None);
        foreach (var old in found.Identity.FindAll(ClaimType).ToList())
            found.Identity.TryRemoveClaim(old);
        found.Identity.AddClaim(new Claim(ClaimType, JsonSerializer.Serialize(roles)));
    }

    /// <summary>The roles noted, or <c>null</c> for an identity AuthWay did not note them in.</summary>
    public static string[]? Of(ClaimsIdentity identity)
    {
        if (identity.FindFirst(ClaimType)?.Value is not { } value)
            return null;
        try
        {
            return JsonSerializer.Deserialize<string[]>(value);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Warns when the application replaced AuthWay's transformation by registering its own after AddAuthWay.</summary>
internal sealed class TransformationCheck(IServiceScopeFactory scopes, ILogger<TransformationCheck> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        if (scope.ServiceProvider.GetService<IClaimsTransformation>() is { } registered and not GroupRolesTransformation)
            logger.LogWarning(
                "Roles from groups are not added to the signed-in user: {Transformation} was registered as " +
                "IClaimsTransformation after AddAuthWay. Register it before, and AuthWay runs after it.",
                registered.GetType().Name);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
