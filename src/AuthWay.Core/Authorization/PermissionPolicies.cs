using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.Authorization;

internal sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

internal sealed class PermissionHandler(IPermissionChecker checker) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (await checker.HasPermissionAsync(context.User, requirement.Permission))
            context.Succeed(requirement);
    }
}

/// <summary>Makes a policy for every <c>perm:...</c> name; the others come from the application's provider.</summary>
internal sealed class PermissionPolicyProvider(IAuthorizationPolicyProvider inner) : IAuthorizationPolicyProvider
{
    public bool AllowsCachingPolicies => inner.AllowsCachingPolicies;

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => inner.GetDefaultPolicyAsync();

    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => inner.GetFallbackPolicyAsync();

    public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) =>
        PermissionNames.FromPolicy(policyName) is { } permission
            ? Task.FromResult<AuthorizationPolicy?>(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(permission))
                .Build())
            : inner.GetPolicyAsync(policyName);
}

internal static class PermissionPolicies
{
    public static void AddPermissionPolicies(this IServiceCollection services)
    {
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
        services.Decorate<IAuthorizationPolicyProvider>((provider, inner) => new PermissionPolicyProvider(
            inner ?? ActivatorUtilities.CreateInstance<DefaultAuthorizationPolicyProvider>(provider)));
    }
}
