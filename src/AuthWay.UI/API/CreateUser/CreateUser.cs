using System.ComponentModel.DataAnnotations;
using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.CreateUser;

/// <param name="Password">Optional: without one the user signs in another way, e.g. with an external login.</param>
internal record CreateUser([Required] string UserName, string? Email, bool EmailConfirmed, string? Password)
    : IRequest<CreatedUser>;

internal record CreatedUser(string Id);

internal sealed class CreateUserHandler(Directory directory) : IRequestHandler<CreateUser, CreatedUser>
{
    public async Task<CreatedUser> HandleAsync(CreateUser request, CancellationToken cancellationToken) =>
        new(await directory.Call(d => d.CreateUserAsync(
            new NewUser(request.UserName, request.Email, request.EmailConfirmed, request.Password),
            cancellationToken)));
}
