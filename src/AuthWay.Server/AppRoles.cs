using Kododo.AuthWay.Authorization;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;

namespace Kododo.AuthWay.Server;

/// <summary>Keeps the roles of the applications of the panel when a role is renamed or deleted.</summary>
internal sealed class AppRoles(IOpenIddictApplicationManager applications, ILogger<AppRoles> logger) : IRoleHolders
{
    public Task RenameAsync(string oldName, string newName, CancellationToken cancellationToken) =>
        ChangeAsync(oldName, newName, cancellationToken);

    public Task RemoveAsync(string name, CancellationToken cancellationToken) => ChangeAsync(name, null, cancellationToken);

    private async Task ChangeAsync(string name, string? newName, CancellationToken cancellationToken)
    {
        var changed = new List<(object App, OpenIddictApplicationDescriptor Descriptor)>();
        await foreach (var app in applications.ListAsync(cancellationToken: cancellationToken))
        {
            var descriptor = new OpenIddictApplicationDescriptor();
            await applications.PopulateAsync(descriptor, app, cancellationToken);
            var roles = ServerApps.ReadRoles(descriptor.Properties);
            if (!roles.Contains(name, StringComparer.Ordinal))
                continue;
            if (descriptor.Properties.ContainsKey(ServerApps.FromCode))
            {
                logger.LogWarning(
                    "The client {Client} has the role {Role} in the code, which was renamed or deleted; change the code.",
                    descriptor.ClientId, name);
                continue;
            }
            ServerApps.WriteRoles(descriptor.Properties, [.. roles.Where(r => r != name), .. newName is null ? [] : new[] { newName }]);
            changed.Add((app, descriptor));
        }
        foreach (var (app, descriptor) in changed)
            await applications.UpdateAsync(app, descriptor, cancellationToken);
    }
}
