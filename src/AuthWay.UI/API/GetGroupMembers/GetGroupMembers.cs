using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetGroupMembers;

/// <summary>A page of the members of the group itself.</summary>
internal record GetGroupMembers(Guid Id, int Page = 1, int PageSize = 25) : IRequest<GroupMemberPage>;

internal sealed class GetGroupMembersHandler(IGroupDirectory groups) : IRequestHandler<GetGroupMembers, GroupMemberPage>
{
    public Task<GroupMemberPage> HandleAsync(GetGroupMembers request, CancellationToken cancellationToken) =>
        Failures.Translate(() => groups.GetMembersAsync(request.Id, request.Page, request.PageSize, cancellationToken));
}
