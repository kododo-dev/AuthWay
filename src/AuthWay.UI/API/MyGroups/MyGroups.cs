using System.ComponentModel.DataAnnotations;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.UI.API.MyGroups;

/// <summary>The groups the signed-in user manages, with those below them.</summary>
internal record GetMyGroups : IRequest<ManagedGroup[]>;

internal sealed class GetMyGroupsHandler(Admin admin) : IRequestHandler<GetMyGroups, ManagedGroup[]>
{
    public Task<ManagedGroup[]> HandleAsync(GetMyGroups request, CancellationToken cancellationToken) =>
        admin.Call((groups, user) => groups.GetGroupsAsync(user, cancellationToken));
}

/// <summary>A page of the members of these groups, or of one of them.</summary>
internal record GetMyGroupMembers(Guid? GroupId, string? Search, int Page = 1, int PageSize = 25) : IRequest<ManagedMemberPage>;

internal sealed class GetMyGroupMembersHandler(Admin admin) : IRequestHandler<GetMyGroupMembers, ManagedMemberPage>
{
    public Task<ManagedMemberPage> HandleAsync(GetMyGroupMembers request, CancellationToken cancellationToken) =>
        admin.Call((groups, user) =>
            groups.GetMembersAsync(user, request.GroupId, request.Search, request.Page, request.PageSize, cancellationToken));
}

/// <summary>Adds the user with this name or email to the group.</summary>
internal record AddMyGroupMember(Guid GroupId, [Required] string Name) : IRequest;

internal sealed class AddMyGroupMemberHandler(Admin admin) : IRequestHandler<AddMyGroupMember>
{
    public Task HandleAsync(AddMyGroupMember request, CancellationToken cancellationToken) =>
        admin.Call((groups, user) => groups.AddAsync(user, request.GroupId, request.Name, cancellationToken));
}

internal record RemoveMyGroupMember(Guid GroupId, [Required] string UserId) : IRequest;

internal sealed class RemoveMyGroupMemberHandler(Admin admin) : IRequestHandler<RemoveMyGroupMember>
{
    public Task HandleAsync(RemoveMyGroupMember request, CancellationToken cancellationToken) =>
        admin.Call((groups, user) => groups.RemoveAsync(user, request.GroupId, request.UserId, cancellationToken));
}

internal record MoveMyGroupMember(Guid GroupId, Guid ToGroupId, [Required] string UserId) : IRequest;

internal sealed class MoveMyGroupMemberHandler(Admin admin) : IRequestHandler<MoveMyGroupMember>
{
    public Task HandleAsync(MoveMyGroupMember request, CancellationToken cancellationToken) =>
        admin.Call((groups, user) => groups.MoveAsync(user, request.GroupId, request.ToGroupId, request.UserId, cancellationToken));
}

/// <summary>Group administration for these handlers, in the name of the signed-in user.</summary>
internal sealed class Admin(IGroupAdmin groups, IAccessReader access, IHttpContextAccessor http)
{
    public Task<T> Call<T>(Func<IGroupAdmin, string, Task<T>> action) => Failures.Translate(() => action(groups,
        access.FindUser(http.HttpContext!.User)?.UserId ?? throw new RequestException("Sign in first.", StatusCodes.Status403Forbidden)));

    public Task Call(Func<IGroupAdmin, string, Task> action) => Call(async (groups, user) =>
    {
        await action(groups, user);
        return true;
    });
}
