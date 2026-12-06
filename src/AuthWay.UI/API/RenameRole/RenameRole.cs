using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.RenameRole;

internal record RenameRole([Required] string Id, [Required] string Name) : IRequest;

internal sealed class RenameRoleHandler(Directory directory) : IRequestHandler<RenameRole>
{
    public Task HandleAsync(RenameRole request, CancellationToken cancellationToken) =>
        directory.Call(d => d.RenameRoleAsync(request.Id, request.Name, cancellationToken));
}
