using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetRoles;

/// <summary>The roles with the number of their users.</summary>
internal record GetRoles : IRequest<RoleSummary[]>;

internal sealed class GetRolesHandler(Directory directory) : IRequestHandler<GetRoles, RoleSummary[]>
{
    public Task<RoleSummary[]> HandleAsync(GetRoles request, CancellationToken cancellationToken) =>
        directory.Call(d => d.GetRolesAsync(cancellationToken));
}
