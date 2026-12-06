using System.Security.Claims;
using Kododo.AuthWay.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay.Authorization;

/// <summary>Works out what users may do. Not generic: ids are strings, as in <see cref="Identity.IUserDirectory"/>.</summary>
internal interface IAccessReader
{
    /// <summary>The identity of the principal that stands for an Identity user, and the user's id.</summary>
    (ClaimsIdentity Identity, string UserId)? FindUser(ClaimsPrincipal principal);

    Task<UserAccess> GetAsync(string userId, CancellationToken cancellationToken);

    /// <summary>As the database has it now, past the cache.</summary>
    Task<UserAccess> LoadAsync(string userId, CancellationToken cancellationToken);

    /// <summary>What the roles give, as the database has it now; for an application that has roles of its own.</summary>
    Task<UserAccess> LoadRolesAsync(IEnumerable<string> roleNames, CancellationToken cancellationToken);

    /// <summary>The name was a role of the role store until AuthWay deleted or renamed it, since the start.</summary>
    bool WasRole(string roleName);

    /// <summary>The roles the user has in the role store, as Identity puts them into the cookie; past the cache.</summary>
    Task<string[]> LoadUserRolesAsync(string userId, CancellationToken cancellationToken);
}

internal sealed class AccessReader<TUser, TRole, TKey>(
    IServiceScopeFactory scopes,
    AccessCache cache,
    AuthWayOptions options,
    IOptions<IdentityOptions> identityOptions) : IAccessReader
    where TUser : IdentityUser<TKey>
    where TRole : IdentityRole<TKey>
    where TKey : IEquatable<TKey>
{
    public (ClaimsIdentity Identity, string UserId)? FindUser(ClaimsPrincipal principal)
    {
        foreach (var identity in principal.Identities)
        {
            if (!identity.IsAuthenticated || !options.AuthenticationTypes.Contains(identity.AuthenticationType!))
                continue;
            if (identity.FindFirst(identityOptions.Value.ClaimsIdentity.UserIdClaimType)?.Value is { Length: > 0 } id)
                return (identity, id);
        }
        return null;
    }

    public Task<UserAccess> GetAsync(string userId, CancellationToken cancellationToken) =>
        cache.GetAsync(userId, () => LoadAsync(userId, cancellationToken));

    public async Task<UserAccess> LoadAsync(string userId, CancellationToken cancellationToken)
    {
        if (!Keys<TKey>.TryParse(userId, out _))
            return UserAccess.None;

        // A scope of its own: the caller may be in the middle of something else with the application's contexts.
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var users = services.GetRequiredService<UserManager<TUser>>();
        var roleManager = services.GetService<RoleManager<TRole>>();
        if (roleManager is null || !users.SupportsUserRole || await users.FindByIdAsync(userId) is not { } user)
            return UserAccess.None;

        var roles = new Dictionary<TKey, string>();
        var grants = new List<RoleGrant>();
        foreach (var name in await users.GetRolesAsync(user))
        {
            if (await roleManager.FindByNameAsync(name) is not { } role)
                continue;
            roles[role.Id] = role.Name ?? name;
            grants.Add(Grant(roles[role.Id], null, null));
        }

        if (services.GetService<AuthWayDbContext<TKey>>() is not { } context)
            return new UserAccess([.. grants], []);

        foreach (var (groupId, path, roleId) in await GroupRolesAsync(context, user.Id, cancellationToken))
        {
            if (!roles.ContainsKey(roleId))
            {
                if ((await roleManager.FindByIdAsync(Keys<TKey>.Format(roleId)))?.Name is not { } name)
                    continue;
                roles[roleId] = name;
            }
            grants.Add(Grant(roles[roleId], groupId, path));
        }

        var roleIds = roles.Keys.ToList();
        var permissions = await context.RolePermissions.AsNoTracking()
            .Where(p => roleIds.Contains(p.RoleId))
            .ToListAsync(cancellationToken);
        return new UserAccess(
            [.. grants],
            [.. permissions.Select(p => new PermissionGrant(p.Permission, roles[p.RoleId]))]);
    }

    public bool WasRole(string roleName) => cache.WasRole(roleName);

    public async Task<string[]> LoadUserRolesAsync(string userId, CancellationToken cancellationToken)
    {
        if (!Keys<TKey>.TryParse(userId, out _))
            return [];
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<TUser>>();
        if (!users.SupportsUserRole || await users.FindByIdAsync(userId) is not { } user)
            return [];
        return [.. await users.GetRolesAsync(user)];
    }

    public async Task<UserAccess> LoadRolesAsync(IEnumerable<string> roleNames, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        if (services.GetService<RoleManager<TRole>>() is not { } roleManager)
            return UserAccess.None;

        var roles = new Dictionary<TKey, string>();
        foreach (var name in roleNames.Distinct(StringComparer.Ordinal))
            if (await roleManager.FindByNameAsync(name) is { } role)
                roles[role.Id] = role.Name ?? name;
        var grants = roles.Values.Select(r => Grant(r, null, null)).ToArray();
        if (roles.Count == 0 || services.GetService<AuthWayDbContext<TKey>>() is not { } context)
            return new UserAccess(grants, []);

        var roleIds = roles.Keys.ToList();
        var permissions = await context.RolePermissions.AsNoTracking()
            .Where(p => roleIds.Contains(p.RoleId))
            .ToListAsync(cancellationToken);
        return new UserAccess(grants, [.. permissions.Select(p => new PermissionGrant(p.Permission, roles[p.RoleId]))]);
    }

    /// <summary>The roles of the user's groups and of the groups above them, each with the names down to the user's group.</summary>
    private static async Task<List<(Guid GroupId, string Path, TKey RoleId)>> GroupRolesAsync(
        AuthWayDbContext<TKey> context, TKey userId, CancellationToken cancellationToken)
    {
        var own = await context.GroupMembers.AsNoTracking()
            .Where(m => m.UserId.Equals(userId))
            .Join(context.Groups, m => m.GroupId, g => g.Id, (_, g) => g.Path)
            .ToListAsync(cancellationToken);
        if (own.Count == 0)
            return [];

        var chains = own.Select(GroupPaths.Ids).ToList();
        var ids = chains.SelectMany(c => c).Distinct().ToList();
        var names = await context.Groups.AsNoTracking()
            .Where(g => ids.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => g.Name, cancellationToken);
        var roles = await context.GroupRoles.AsNoTracking()
            .Where(r => ids.Contains(r.GroupId))
            .ToListAsync(cancellationToken);
        var rolesOf = roles.ToLookup(r => r.GroupId, r => r.RoleId);

        return
        [
            .. from chain in chains
               let path = string.Join(" > ", chain.Select(id => names.GetValueOrDefault(id, "?")))
               from id in chain
               from role in rolesOf[id]
               select (id, path, role),
        ];
    }

    private RoleGrant Grant(string role, Guid? groupId, string? group) =>
        new(role, groupId, group, options.RolesWithAllPermissions.Contains(role));
}
