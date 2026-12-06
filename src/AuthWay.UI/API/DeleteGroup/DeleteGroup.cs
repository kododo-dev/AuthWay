using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.DeleteGroup;

/// <summary>Deletes the group; the groups below it move up to its parent, unless they are to be deleted too.</summary>
internal record DeleteGroup(Guid Id, bool DeleteChildren) : IRequest;

internal sealed class DeleteGroupHandler(IGroupDirectory groups) : IRequestHandler<DeleteGroup>
{
    public Task HandleAsync(DeleteGroup request, CancellationToken cancellationToken) =>
        Failures.Translate(() => groups.DeleteAsync(request.Id, request.DeleteChildren, cancellationToken));
}
