using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.CreateRole;

internal record CreateRole([Required] string Name) : IRequest<CreatedRole>;

internal record CreatedRole(string Id);

internal sealed class CreateRoleHandler(Directory directory) : IRequestHandler<CreateRole, CreatedRole>
{
    public async Task<CreatedRole> HandleAsync(CreateRole request, CancellationToken cancellationToken) =>
        new(await directory.Call(d => d.CreateRoleAsync(request.Name, cancellationToken)));
}
