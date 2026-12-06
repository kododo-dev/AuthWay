using Kododo.AuthWay.Authorization;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetPermissions;

/// <summary>The permissions the application knows and the roles that have them.</summary>
internal record GetPermissions : IRequest<PermissionMatrix>;

internal sealed class GetPermissionsHandler(IPermissionDirectory permissions) : IRequestHandler<GetPermissions, PermissionMatrix>
{
    public Task<PermissionMatrix> HandleAsync(GetPermissions request, CancellationToken cancellationToken) =>
        Failures.Translate(() => permissions.GetAsync(cancellationToken));
}
