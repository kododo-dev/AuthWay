using System.ComponentModel.DataAnnotations;
using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.SetGroupAdmin;

internal record SetGroupAdmin(Guid Id, [Required] string UserId, bool Admin) : IRequest;

internal sealed class SetGroupAdminHandler(IGroupDirectory groups) : IRequestHandler<SetGroupAdmin>
{
    public Task HandleAsync(SetGroupAdmin request, CancellationToken cancellationToken) =>
        Failures.Translate(() => groups.SetAdminAsync(request.Id, request.UserId, request.Admin, cancellationToken));
}
