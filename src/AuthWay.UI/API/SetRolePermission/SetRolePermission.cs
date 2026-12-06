using System.ComponentModel.DataAnnotations;
using Kododo.AuthWay.Authorization;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.SetRolePermission;

internal record SetRolePermission([Required] string RoleId, [Required] string Permission, bool Granted) : IRequest;

internal sealed class SetRolePermissionHandler(IPermissionDirectory permissions) : IRequestHandler<SetRolePermission>
{
    public Task HandleAsync(SetRolePermission request, CancellationToken cancellationToken) =>
        Failures.Translate(() => permissions.SetAsync(request.RoleId, request.Permission, request.Granted, cancellationToken));
}
