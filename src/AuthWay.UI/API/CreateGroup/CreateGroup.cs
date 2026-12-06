using System.ComponentModel.DataAnnotations;
using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.CreateGroup;

/// <param name="ParentId">The group above; without one the group is at the top of the tree.</param>
internal record CreateGroup([Required] string Name, string? Description, Guid? ParentId) : IRequest<CreatedGroup>;

internal record CreatedGroup(Guid Id);

internal sealed class CreateGroupHandler(IGroupDirectory groups) : IRequestHandler<CreateGroup, CreatedGroup>
{
    public async Task<CreatedGroup> HandleAsync(CreateGroup request, CancellationToken cancellationToken) =>
        new(await Failures.Translate(() =>
            groups.CreateAsync(request.Name, request.Description, request.ParentId, cancellationToken)));
}
