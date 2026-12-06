using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetGroups;

/// <summary>Every group; the tree is in the parent ids.</summary>
internal record GetGroups : IRequest<GroupSummary[]>;

internal sealed class GetGroupsHandler(IGroupDirectory groups) : IRequestHandler<GetGroups, GroupSummary[]>
{
    public Task<GroupSummary[]> HandleAsync(GetGroups request, CancellationToken cancellationToken) =>
        Failures.Translate(() => groups.GetAllAsync(cancellationToken));
}
