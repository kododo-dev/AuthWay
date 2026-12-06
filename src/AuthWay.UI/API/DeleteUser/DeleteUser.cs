using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.DeleteUser;

internal record DeleteUser([Required] string Id) : IRequest;

internal sealed class DeleteUserHandler(Directory directory) : IRequestHandler<DeleteUser>
{
    public Task HandleAsync(DeleteUser request, CancellationToken cancellationToken)
    {
        directory.NotSelf(request.Id, "You cannot delete your own account.");
        return directory.Call(d => d.DeleteUserAsync(request.Id, cancellationToken));
    }
}
