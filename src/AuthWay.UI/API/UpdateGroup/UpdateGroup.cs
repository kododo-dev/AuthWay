using System.ComponentModel.DataAnnotations;
using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.UpdateGroup;

internal record UpdateGroup(Guid Id, [Required] string Name, string? Description) : IRequest;

internal sealed class UpdateGroupHandler(IGroupDirectory groups) : IRequestHandler<UpdateGroup>
{
    public Task HandleAsync(UpdateGroup request, CancellationToken cancellationToken) =>
        Failures.Translate(() => groups.UpdateAsync(request.Id, request.Name, request.Description, cancellationToken));
}
