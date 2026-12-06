using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.SetUserRoles;

/// <summary>Gives the user exactly these roles.</summary>
internal record SetUserRoles([Required] string Id, string[] Roles) : IRequest;

internal sealed class SetUserRolesHandler(Directory directory) : IRequestHandler<SetUserRoles>
{
    public Task HandleAsync(SetUserRoles request, CancellationToken cancellationToken) =>
        directory.Call(d => d.SetRolesAsync(request.Id, request.Roles ?? [], cancellationToken));
}
