using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetUserAccess;

/// <summary>The groups of the user, and the roles and permissions that result, with where they come from.</summary>
internal record GetUserAccess(string Id) : IRequest<UserAccessDetails>;

/// <param name="Groups">The ids of the groups the user is a member of.</param>
/// <param name="Roles">One entry for each way the user has a role.</param>
internal record UserAccessDetails(Guid[] Groups, RoleGrant[] Roles, bool AllPermissions, EffectivePermission[] Permissions);

/// <param name="Roles">The roles of the user that give the permission.</param>
internal record EffectivePermission(string Name, string? Title, string[] Roles);

internal sealed class GetUserAccessHandler(IAccessReader access, IGroupDirectory groups, PermissionCatalog catalog)
    : IRequestHandler<GetUserAccess, UserAccessDetails>
{
    public Task<UserAccessDetails> HandleAsync(GetUserAccess request, CancellationToken cancellationToken) =>
        Failures.Translate(async () =>
        {
            var ofUser = await groups.GetGroupsOfUserAsync(request.Id, cancellationToken);
            var loaded = await access.LoadAsync(request.Id, cancellationToken);
            var all = loaded.Roles.Where(r => r.AllPermissions).Select(r => r.Role).ToArray();
            var grants = loaded.Permissions.ToLookup(p => p.Permission, p => p.Role, PermissionNames.Comparer);

            return new UserAccessDetails(
                ofUser,
                loaded.Roles,
                loaded.HasAllPermissions,
                [
                    .. catalog.All
                        .Where(p => loaded.Has(p.Name))
                        .Select(p => new EffectivePermission(
                            p.Name, p.Title,
                            [.. all.Concat(grants[p.Name]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)])),
                ]);
        });
}
