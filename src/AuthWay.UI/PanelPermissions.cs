using System.Security.Claims;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Groups;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay.UI;

/// <summary>
/// The permission to change things in the panel, and the permissions and roles the application requires to open it:
/// without the first, whoever opens the panel changes everything there.
/// </summary>
internal sealed class PanelPermissions(PanelOptions options, IServiceProvider services) : IAdminPermissions
{
    /// <summary>On the endpoints of the panel.</summary>
    public static readonly object Panel = new PanelEndpoint();

    public async Task<AdminAccess> GetAsync()
    {
        var permissions = new HashSet<string>(PermissionNames.Comparer);
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (options.EditPermission is { } edit)
            permissions.Add(edit);
        var policies = services.GetService<IAuthorizationPolicyProvider>();
        foreach (var endpoint in services.GetService<EndpointDataSource>()?.Endpoints ?? [])
        {
            if (endpoint.Metadata.GetMetadata<PanelEndpoint>() is null)
                continue;
            var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            foreach (var data in authorize)
            {
                var named = !string.IsNullOrWhiteSpace(data.Policy);
                if (PermissionNames.FromPolicy(data.Policy) is { } permission)
                    permissions.Add(permission);
                else if (named && policies is not null && await policies.GetPolicyAsync(data.Policy!) is { } policy)
                    Add(policy);
                var names = data.Roles?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
                roles.UnionWith(names);
                // RequireAuthorization() or [Authorize] alone: what ASP.NET Core does with them.
                if (!named && names.Length == 0 && policies is not null)
                    Add(await policies.GetDefaultPolicyAsync());
            }
            var objects = endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>();
            foreach (var policy in objects)
                Add(policy);
            // Nothing on the endpoint: the fallback policy, if the application has one.
            if (authorize.Count == 0 && objects.Count == 0 && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null
                && policies is not null && await policies.GetFallbackPolicyAsync() is { } fallback)
                Add(fallback);
        }
        return new AdminAccess(permissions, roles);

        // A policy of the application, e.g. RequireRole("Admin") or RequireClaim(ClaimTypes.Role, "Admin").
        void Add(AuthorizationPolicy? policy)
        {
            foreach (var requirement in policy?.Requirements ?? [])
                if (requirement is RolesAuthorizationRequirement allowed)
                    roles.UnionWith(allowed.AllowedRoles);
                else if (requirement is ClaimsAuthorizationRequirement { AllowedValues: { } values } claim && IsRole(claim.ClaimType))
                    roles.UnionWith(values);
                else if (requirement is PermissionRequirement required)
                    permissions.Add(required.Permission);
        }

        bool IsRole(string type) =>
            type is ClaimTypes.Role or "role"
            || type == services.GetService<IOptions<IdentityOptions>>()?.Value.ClaimsIdentity.RoleClaimType;
    }

    private sealed class PanelEndpoint;
}
