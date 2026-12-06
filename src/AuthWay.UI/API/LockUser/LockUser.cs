using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.LockUser;

/// <summary>Locks the user out and signs them out; until <paramref name="Until"/>, or for good without it.</summary>
internal record LockUser([Required] string Id, DateTimeOffset? Until) : IRequest;

internal sealed class LockUserHandler(Directory directory) : IRequestHandler<LockUser>
{
    public Task HandleAsync(LockUser request, CancellationToken cancellationToken)
    {
        directory.NotSelf(request.Id, "You cannot lock your own account.");
        return directory.Call(d => d.LockAsync(request.Id, request.Until, cancellationToken));
    }
}
