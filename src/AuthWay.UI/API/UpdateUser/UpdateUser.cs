using System.ComponentModel.DataAnnotations;
using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.UpdateUser;

internal record UpdateUser([Required] string Id, [Required] string UserName, string? Email, bool EmailConfirmed, string? PhoneNumber)
    : IRequest;

internal sealed class UpdateUserHandler(Directory directory) : IRequestHandler<UpdateUser>
{
    public Task HandleAsync(UpdateUser request, CancellationToken cancellationToken) =>
        directory.Call(d => d.UpdateUserAsync(
            request.Id,
            new UserChanges(request.UserName, request.Email, request.EmailConfirmed, request.PhoneNumber),
            cancellationToken));
}
