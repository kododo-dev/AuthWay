using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kododo.AuthWay.Events;

/// <summary>Deletes expired sessions and old events, every hour.</summary>
internal sealed class Maintenance<TKey>(
    IServiceScopeFactory scopes, AuthWayOptions options, ILogger<Maintenance<TKey>> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try
                {
                    await CleanAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(e, "Expired sessions and old security events were not deleted; the next try is in an hour.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    internal async Task CleanAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthWayDbContext<TKey>>();
        var now = DateTime.UtcNow;
        await db.Sessions.Where(s => s.ExpiresAt < now).ExecuteDeleteAsync(cancellationToken);
        if (options.SecurityEventRetention is { } retention)
        {
            var oldest = now - retention;
            await db.SecurityEvents.Where(e => e.Time < oldest).ExecuteDeleteAsync(cancellationToken);
        }
    }
}
