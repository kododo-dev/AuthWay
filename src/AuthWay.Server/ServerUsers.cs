using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.Server;

/// <param name="Stamp">Changes with the password and the second factor, and when the user is signed out everywhere.</param>
internal sealed record ServerUser(string Id, string? Name, string? Email, bool EmailConfirmed, string Stamp);

internal interface IServerUsers
{
    /// <summary><c>null</c> also when the user may not sign in now.</summary>
    Task<ServerUser?> FindAsync(string? id);

    /// <summary>The names of the roles, also those of groups.</summary>
    Task<string[]> GetRolesAsync(string id, CancellationToken cancellationToken);

    /// <summary>The permissions the API may know, as the database has them now.</summary>
    Task<string[]> GetPermissionsAsync(string id, ServerApi api, CancellationToken cancellationToken);

    /// <summary>
    /// What the roles of an application give that the API may know. Only what roles grant one by one: a role with all
    /// permissions gives an application nothing.
    /// </summary>
    Task<string[]> GetAppPermissionsAsync(IReadOnlyList<string> roles, ServerApi api, CancellationToken cancellationToken);
}

internal sealed class ServerUsers<TUser, TKey>(
    UserManager<TUser> users, IServiceProvider services, IAccessReader access, PermissionCatalog catalog) : IServerUsers
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    public async Task<ServerUser?> FindAsync(string? id)
    {
        if (id is null || !Keys<TKey>.TryParse(id, out _) || await users.FindByIdAsync(id) is not { } user)
            return null;
        if (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
            return null;
        if (services.GetService<SignInManager<TUser>>() is { } signIn && !await signIn.CanSignInAsync(user))
            return null;
        return new ServerUser(
            Keys<TKey>.Format(user.Id),
            await users.GetUserNameAsync(user),
            users.SupportsUserEmail ? await users.GetEmailAsync(user) : null,
            users.SupportsUserEmail && await users.IsEmailConfirmedAsync(user),
            users.SupportsUserSecurityStamp ? await users.GetSecurityStampAsync(user) : "");
    }

    public async Task<string[]> GetRolesAsync(string id, CancellationToken cancellationToken) =>
        [.. (await access.LoadAsync(id, cancellationToken)).Roles.Select(r => r.Role).Distinct(StringComparer.Ordinal)];

    public async Task<string[]> GetPermissionsAsync(string id, ServerApi api, CancellationToken cancellationToken)
    {
        var granted = await access.LoadAsync(id, cancellationToken);
        return [.. catalog.All.Select(p => p.Name).Where(p => api.Knows(p) && granted.Has(p))];
    }

    public async Task<string[]> GetAppPermissionsAsync(IReadOnlyList<string> roles, ServerApi api, CancellationToken cancellationToken)
    {
        if (roles.Count == 0)
            return [];
        var granted = (await access.LoadRolesAsync(roles, cancellationToken)).Permissions
            .Select(p => p.Permission).ToHashSet(PermissionNames.Comparer);
        return [.. catalog.All.Select(p => p.Name).Where(p => api.Knows(p) && granted.Contains(p))];
    }
}
