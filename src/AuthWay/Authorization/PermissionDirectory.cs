using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.Authorization;

internal interface IPermissionDirectory
{
    Task<PermissionMatrix> GetAsync(CancellationToken cancellationToken);

    Task SetAsync(string roleId, string permission, bool granted, CancellationToken cancellationToken);
}

internal sealed record PermissionMatrix(PermissionInfo[] Permissions, RolePermissions[] Roles);

internal sealed record PermissionInfo(string Name, string Group, string? Title, string? Description);

/// <param name="All">The role has every permission by <c>GrantAllPermissionsTo</c>.</param>
internal sealed record RolePermissions(string Id, string Name, bool All, string[] Permissions);

internal sealed class PermissionDirectory<TRole, TKey>(
    IServiceProvider services,
    PermissionCatalog catalog,
    AccessCache cache,
    AuthWayOptions options,
    ISecurityEvents events) : IPermissionDirectory
    where TRole : IdentityRole<TKey>
    where TKey : IEquatable<TKey>
{
    public async Task<PermissionMatrix> GetAsync(CancellationToken cancellationToken)
    {
        var (context, roles) = Require();
        if (!roles.SupportsQueryableRoles)
            throw new DirectoryException(DirectoryError.NotSupported, "The role store cannot list roles.");

        var all = roles.Roles.OrderBy(r => r.NormalizedName).ToList();
        var granted = (await context.RolePermissions.AsNoTracking().ToListAsync(cancellationToken))
            .ToLookup(p => p.RoleId, p => p.Permission);
        var permissions = catalog.All;

        return new PermissionMatrix(
            [.. permissions.Select(p => new PermissionInfo(p.Name, p.Group, p.Title, p.Description))],
            [
                .. all.Select(r =>
                {
                    var ofRole = granted[r.Id].ToHashSet(PermissionNames.Comparer);
                    return new RolePermissions(
                        Keys<TKey>.Format(r.Id),
                        r.Name ?? "",
                        options.RolesWithAllPermissions.Contains(r.Name ?? ""),
                        [.. permissions.Select(p => p.Name).Where(ofRole.Contains)]);
                }),
            ]);
    }

    public async Task SetAsync(string roleId, string permission, bool granted, CancellationToken cancellationToken)
    {
        var (context, roles) = Require();
        var name = catalog.Find(permission)
            ?? throw DirectoryException.NotFound($"The permission {permission} does not exist.");
        var role = (Keys<TKey>.TryParse(roleId, out _) ? await roles.FindByIdAsync(roleId) : null)
            ?? throw DirectoryException.NotFound($"The role {roleId} does not exist.");
        if (options.RolesWithAllPermissions.Contains(role.Name ?? ""))
            throw new DirectoryException(DirectoryError.Conflict, $"The role {role.Name} always has every permission.");

        // Compared here and not in the database: case matters in PostgreSQL and usually not in SQL Server.
        var current = (await context.RolePermissions.Where(p => p.RoleId.Equals(role.Id)).ToListAsync(cancellationToken))
            .Where(p => PermissionNames.Comparer.Equals(p.Permission, name))
            .ToList();
        if (granted && current.Count == 0)
            context.RolePermissions.Add(new DbRolePermission<TKey> { RoleId = role.Id, Permission = name });
        else if (!granted)
            context.RolePermissions.RemoveRange(current);

        var changed = await context.SaveChangesAsync(cancellationToken) > 0;
        cache.Invalidate();
        if (changed)
            await events.RecordAsync(new SecurityEvent(
                granted ? SecurityEventTypes.PermissionGranted : SecurityEventTypes.PermissionRevoked,
                Details: new Dictionary<string, string?> { ["role"] = role.Name, ["permission"] = name }), CancellationToken.None);
    }

    private (AuthWayDbContext<TKey> Context, RoleManager<TRole> Roles) Require()
    {
        if (services.GetService<AuthWayDbContext<TKey>>() is not { } context)
            throw DirectoryException.NoDatabase();
        if (services.GetService<RoleManager<TRole>>() is not { } roles)
            throw new DirectoryException(
                DirectoryError.NotSupported,
                "The application has no roles: add them to Identity with AddRoles<TRole>().");
        return (context, roles);
    }
}
