using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.Authorization;

/// <summary>
/// The permissions the application knows: the defined ones, then those only required by endpoints, e.g. with
/// <c>app.UseConfigWay().RequirePermission("configway")</c>.
/// </summary>
internal sealed class PermissionCatalog(IReadOnlyList<PermissionDefinition> defined, IServiceProvider services)
{
    public IReadOnlyList<PermissionDefinition> All
    {
        get
        {
            var known = defined.Select(p => p.Name).ToHashSet(PermissionNames.Comparer);
            var endpoints = services.GetService<EndpointDataSource>()?.Endpoints ?? [];
            var required = endpoints
                .SelectMany(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>())
                .Select(a => PermissionNames.FromPolicy(a.Policy))
                .OfType<string>()
                .Where(known.Add)
                .Order(PermissionNames.Comparer)
                .Select(name => new PermissionDefinition(name, GroupOf(name)));
            return [.. defined, .. required];
        }
    }

    /// <summary>The permission as the application spells it, or <c>null</c> when it does not know it.</summary>
    public string? Find(string name) => All.FirstOrDefault(p => PermissionNames.Comparer.Equals(p.Name, name))?.Name;

    /// <summary>The first part of the name, e.g. <c>orders</c> of <c>orders.edit</c>.</summary>
    private static string GroupOf(string name) => name.Split('.', ':')[0] is { Length: > 0 } first ? first : name;
}
