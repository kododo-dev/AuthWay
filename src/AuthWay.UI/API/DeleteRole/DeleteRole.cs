using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.DeleteRole;

/// <summary>Deletes the role; its users lose it.</summary>
internal record DeleteRole([Required] string Id) : IRequest;

internal sealed class DeleteRoleHandler(Directory directory) : IRequestHandler<DeleteRole>
{
    public Task HandleAsync(DeleteRole request, CancellationToken cancellationToken) =>
        directory.Call(d => d.DeleteRoleAsync(request.Id, cancellationToken));
}
