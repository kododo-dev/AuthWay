using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Groups;
using Microsoft.AspNetCore.Authorization;

namespace Kododo.AuthWay.UI;

/// <summary>The user is the administrator of at least one group.</summary>
internal sealed class GroupAdminRequirement : IAuthorizationRequirement
{
    public static AuthorizationPolicy Policy { get; } =
        new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(new GroupAdminRequirement()).Build();
}

internal sealed class GroupAdminHandler(IGroupAdmin groups, IAccessReader access) : AuthorizationHandler<GroupAdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, GroupAdminRequirement requirement)
    {
        if (access.FindUser(context.User) is { } user && await groups.IsAdminAsync(user.UserId, CancellationToken.None))
            context.Succeed(requirement);
    }
}
