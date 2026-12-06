using Kododo.AuthWay.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kododo.AuthWay.Data;

/// <summary>
/// Brings AuthWay's tables up to date when the application starts: the Identity tables first when AuthWay keeps the
/// users itself, then those of the server, then its own.
/// </summary>
internal sealed class Migrator<TKey>(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<AuthWayIdentityDbContext>() is { } identity)
            await identity.Database.MigrateAsync(cancellationToken);

        if (scope.ServiceProvider.GetService<AuthWayServerDbContext>() is { } server)
            await server.Database.MigrateAsync(cancellationToken);

        var context = scope.ServiceProvider.GetRequiredService<AuthWayDbContext<TKey>>();
        await context.Database.MigrateAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
