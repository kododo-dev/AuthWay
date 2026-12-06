using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.UnlockUser;

internal record UnlockUser([Required] string Id) : IRequest;

internal sealed class UnlockUserHandler(Directory directory) : IRequestHandler<UnlockUser>
{
    public Task HandleAsync(UnlockUser request, CancellationToken cancellationToken) =>
        directory.Call(d => d.UnlockAsync(request.Id, cancellationToken));
}
