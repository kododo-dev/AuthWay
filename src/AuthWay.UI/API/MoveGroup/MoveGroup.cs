using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.MoveGroup;

/// <summary>Moves the group with everything below it; to the top of the tree without a parent.</summary>
internal record MoveGroup(Guid Id, Guid? ParentId) : IRequest;

internal sealed class MoveGroupHandler(IGroupDirectory groups) : IRequestHandler<MoveGroup>
{
    public Task HandleAsync(MoveGroup request, CancellationToken cancellationToken) =>
        Failures.Translate(() => groups.MoveAsync(request.Id, request.ParentId, cancellationToken));
}
