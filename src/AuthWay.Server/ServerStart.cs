using System.Text.Json;
using Kododo.AuthWay.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Kododo.AuthWay.Server;

/// <summary>Reads the keys and saves the applications of the code, before the first request; then keeps order every hour.</summary>
internal sealed class ServerStart(
    IServiceScopeFactory scopes, ServerKeys keys, ServerOptions options, AuthWayOptions authWay, TimeProvider time, ILogger<ServerStart> logger,
    IAccountSettings? account = null)
    : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.Clients.Any(c => c.RequireConsent) && account is null)
            throw new InvalidOperationException("Asking users for consent needs the account pages: call AddAccountPages.");
        // An application never has everything: a stolen secret would be as bad as the password of an administrator.
        if (options.Clients.SelectMany(c => c.Roles.Select(r => (c.Id, Role: r))).FirstOrDefault(x => authWay.RolesWithAllPermissions.Contains(x.Role)) is { Id: { } client } found)
            throw new InvalidOperationException($"The client {client} has the role {found.Role}, which has all permissions. Give it a role with only the permissions it needs.");
        await keys.RefreshAsync(cancellationToken);
        await CheckApisAsync(cancellationToken);
        await SaveClientsAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    /// <summary>An API of the code with the name of an application added in the panel would get its ID tokens.</summary>
    internal async Task CheckApisAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        await foreach (var application in applications.ListAsync(cancellationToken: cancellationToken))
        {
            var id = await applications.GetClientIdAsync(application, cancellationToken);
            if (options.Clients.Any(c => c.Id == id))
                continue;
            if (options.Apis.FirstOrDefault(a => a.Name.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } api)
                throw new InvalidOperationException(
                    $"The API {api.Name} has the name of the application {id}, which was added in the panel. Rename the API in the code, or delete the application in the panel.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await keys.RefreshAsync(stoppingToken);
                    await SaveClientsAsync(stoppingToken);
                    await PruneAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(e, "The keys or the old tokens of the server were not updated; the next try is in an hour.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Not at once: whether a refresh token is used twice is seen from the old one.</summary>
    private async Task PruneAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var before = time.GetUtcNow() - options.LongestToken;
        await scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>().PruneAsync(before, cancellationToken);
        await scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>().PruneAsync(before, cancellationToken);
    }

    internal async Task SaveClientsAsync(CancellationToken cancellationToken)
    {
        foreach (var client in options.Clients)
        {
            // Another instance may be doing the same.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
                    var descriptor = Describe(client);
                    descriptor.Properties[ServerApps.FromCode] = JsonSerializer.SerializeToElement(true);
                    if (await manager.FindByClientIdAsync(client.Id, cancellationToken) is { } existing)
                    {
                        // One turned off in the panel stays so.
                        if ((await manager.GetPropertiesAsync(existing, cancellationToken)).TryGetValue(ServerApps.Disabled, out var disabled))
                            descriptor.Properties[ServerApps.Disabled] = disabled;
                        await manager.UpdateAsync(existing, descriptor, cancellationToken);
                    }
                    else
                        await manager.CreateAsync(descriptor, cancellationToken);
                    break;
                }
                catch (Exception e) when (attempt < 5 && e is OpenIddictExceptions.ConcurrencyException
                    or OpenIddictExceptions.ValidationException or DbUpdateException)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken);
                }
            }
        }

        try
        {
            await RemoveOldClientsAsync(cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            // The clients of the code are saved; the server can work without this.
            logger.LogError(e, "The clients no longer in the code were not checked; the next try is in an hour.");
        }
    }

    /// <summary>
    /// A client that is no longer in the code is deleted only when it has been missing for <see cref="RemovalDelay"/>.
    /// During a deployment an instance of the old version may start after one of the new version, and must not delete
    /// a client the new code added; the new instances save their clients again every hour, which takes the mark away.
    /// </summary>
    internal async Task RemoveOldClientsAsync(CancellationToken cancellationToken)
    {
        await using var cleaning = scopes.CreateAsyncScope();
        var applications = cleaning.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var now = time.GetUtcNow();
        var missing = new List<(object Application, DateTimeOffset? Since)>();
        await foreach (var application in applications.ListAsync(cancellationToken: cancellationToken))
        {
            var id = await applications.GetClientIdAsync(application, cancellationToken);
            var properties = await applications.GetPropertiesAsync(application, cancellationToken);
            if (properties.ContainsKey(ServerApps.FromCode) && options.Clients.All(c => c.Id != id))
                missing.Add((application, properties.TryGetValue(ServerApps.MissingSince, out var since) ? since.GetDateTimeOffset() : null));
        }
        foreach (var (application, since) in missing)
        {
            var id = await applications.GetClientIdAsync(application, cancellationToken);
            try
            {
                if (since is null)
                {
                    var descriptor = new OpenIddictApplicationDescriptor();
                    await applications.PopulateAsync(descriptor, application, cancellationToken);
                    descriptor.Properties[ServerApps.MissingSince] = JsonSerializer.SerializeToElement(now);
                    await applications.UpdateAsync(application, descriptor, cancellationToken);
                    logger.LogInformation(
                        "The client {Client} is not in the code of this instance. It is deleted if it is still missing after {Delay}.",
                        id, RemovalDelay);
                }
                else if (now - since >= RemovalDelay)
                {
                    logger.LogInformation("The client {Client} is no longer in the code, so it is deleted.", id);
                    await applications.DeleteAsync(application, cancellationToken);
                }
            }
            catch (OpenIddictExceptions.ConcurrencyException)
            {
                // Another instance was first.
            }
        }
    }

    internal static readonly TimeSpan RemovalDelay = TimeSpan.FromDays(1);

    internal static OpenIddictApplicationDescriptor Describe(ServerClient client)
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = client.Id,
            ClientSecret = client.Secret,
            ClientType = client.Secret is null ? ClientTypes.Public : ClientTypes.Confidential,
            ConsentType = client.RequireConsent ? ConsentTypes.Explicit : ConsentTypes.Implicit,
            DisplayName = client.Name ?? client.Id,
            Permissions = { Permissions.Endpoints.Token, Permissions.Endpoints.Revocation },
        };
        if (client.Secret is not null)
            descriptor.Permissions.Add(Permissions.Endpoints.Introspection);
        ServerLogout.SetUri(descriptor.Properties, client.BackChannelLogoutUri);
        ServerApps.WriteRoles(descriptor.Properties, client.Roles);
        foreach (var uri in client.RedirectUris)
            descriptor.RedirectUris.Add(new Uri(uri));
        foreach (var uri in client.PostLogoutRedirectUris)
            descriptor.PostLogoutRedirectUris.Add(new Uri(uri));
        foreach (var scope in client.Scopes)
            descriptor.Permissions.Add(Permissions.Prefixes.Scope + scope);
        if (client.RedirectUris.Count > 0)
        {
            descriptor.Permissions.Add(Permissions.Endpoints.Authorization);
            descriptor.Permissions.Add(Permissions.Endpoints.EndSession);
            descriptor.Permissions.Add(Permissions.GrantTypes.AuthorizationCode);
            descriptor.Permissions.Add(Permissions.ResponseTypes.Code);
            if (client.RequirePkce)
                descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
            if (client.AllowRefreshTokens)
                descriptor.Permissions.Add(Permissions.GrantTypes.RefreshToken);
        }
        if (client.AllowClientCredentials)
            descriptor.Permissions.Add(Permissions.GrantTypes.ClientCredentials);
        return descriptor;
    }
}
