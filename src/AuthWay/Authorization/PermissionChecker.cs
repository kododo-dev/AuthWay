using System.Security.Claims;

namespace Kododo.AuthWay.Authorization;

internal sealed class PermissionChecker(IAccessReader access, PermissionCatalog catalog) : IPermissionChecker
{
    public async Task<bool> HasPermissionAsync(ClaimsPrincipal user, string permission, CancellationToken cancellationToken) =>
        access.FindUser(user) is { } found && await HasPermissionAsync(found.UserId, permission, cancellationToken);

    public async Task<bool> HasPermissionAsync(string userId, string permission, CancellationToken cancellationToken) =>
        (await access.GetAsync(userId, cancellationToken)).Has(permission);

    public async Task<IReadOnlyCollection<string>> GetPermissionsAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (access.FindUser(user) is not { } found)
            return [];
        var granted = await access.GetAsync(found.UserId, cancellationToken);
        return catalog.All.Select(p => p.Name).Where(granted.Has).ToArray();
    }
}
