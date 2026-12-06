using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetUser;

internal record GetUser(string Id) : IRequest<UserDetails>;

internal sealed class GetUserHandler(Directory directory) : IRequestHandler<GetUser, UserDetails>
{
    public async Task<UserDetails> HandleAsync(GetUser request, CancellationToken cancellationToken) =>
        await directory.Call(d => d.GetUserAsync(request.Id, cancellationToken))
            ?? throw RequestException.NotFound($"The user {request.Id} does not exist.");
}
