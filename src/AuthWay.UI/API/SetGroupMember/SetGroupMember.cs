using System.ComponentModel.DataAnnotations;
using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.SetGroupMember;

internal record SetGroupMember(Guid Id, [Required] string UserId, bool Member) : IRequest;

internal sealed class SetGroupMemberHandler(IGroupDirectory groups) : IRequestHandler<SetGroupMember>
{
    public Task HandleAsync(SetGroupMember request, CancellationToken cancellationToken) =>
        Failures.Translate(() => groups.SetMemberAsync(request.Id, request.UserId, request.Member, cancellationToken));
}
