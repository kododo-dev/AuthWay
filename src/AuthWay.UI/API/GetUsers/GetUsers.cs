using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetUsers;

/// <summary>A page of users, by name or email, optionally only locked or unconfirmed ones or both, or the members of a role.</summary>
/// <param name="Filter"><c>all</c>, <c>locked</c>, <c>unconfirmed</c> or <c>attention</c>.</param>
internal record GetUsers(string? Search, string? Filter, string? Role, int Page = 1, int PageSize = 25) : IRequest<UserPage>;

internal sealed class GetUsersHandler(Directory directory) : IRequestHandler<GetUsers, UserPage>
{
    public Task<UserPage> HandleAsync(GetUsers request, CancellationToken cancellationToken) =>
        directory.Call(d => d.FindUsersAsync(
            new UserQuery(request.Search, request.Filter, request.Role, request.Page, request.PageSize),
            cancellationToken));
}
