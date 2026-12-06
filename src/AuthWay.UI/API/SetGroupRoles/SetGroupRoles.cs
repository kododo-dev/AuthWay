using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.SetGroupRoles;

/// <summary>Gives the group exactly these roles.</summary>
internal record SetGroupRoles(Guid Id, string[] Roles) : IRequest;

internal sealed class SetGroupRolesHandler(IGroupDirectory groups) : IRequestHandler<SetGroupRoles>
{
    public Task HandleAsync(SetGroupRoles request, CancellationToken cancellationToken) =>
        Failures.Translate(() => groups.SetRolesAsync(request.Id, request.Roles ?? [], cancellationToken));
}
