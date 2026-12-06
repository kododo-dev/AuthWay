using System.Diagnostics.Metrics;
using System.Text.Json;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kododo.AuthWay.Events;

/// <summary>Records events in the database, in the log and as a metric, and reads them for the panel.</summary>
internal sealed class SecurityEventLog<TKey>(
    IServiceScopeFactory scopes,
    IHttpContextAccessor http,
    IAccessReader access,
    ClientDetails client,
    AuthWayOptions options,
    IMeterFactory meters,
    IEnumerable<IAccountNotices> notices,
    ILogger<SecurityEventLog<TKey>> logger) : ISecurityEvents, IEventDirectory
{
    private const int MaxPageSize = 200;

    private readonly Counter<long> _counter = meters.Create(AuthWayOptions.MeterName)
        .CreateCounter<long>("authway.security_events", description: "Security events recorded by AuthWay.");

    public async Task RecordAsync(SecurityEvent securityEvent, CancellationToken cancellationToken)
    {
        try
        {
            var context = http.HttpContext;
            var actor = context is null ? null : access.FindUser(context.User);
            var actorId = actor?.UserId;
            var actorName = actor?.Identity.Name;
            var details = securityEvent.Details;
            // Whoever acts as another user did it, not that user.
            if (context?.GetImpersonation() is { } impersonation)
            {
                details = new Dictionary<string, string?>(details ?? new Dictionary<string, string?>()) { ["as"] = actorName };
                actorId = impersonation.ActorId;
                actorName = impersonation.ActorName;
            }
            _counter.Add(1, new KeyValuePair<string, object?>("type", securityEvent.Type));
            logger.LogInformation(
                "Security event {Type}, user {UserId}, by {ActorId}", securityEvent.Type, securityEvent.UserId, actorId);

            if (securityEvent.UserId is { } userId)
                foreach (var notice in notices)
                    notice.Happened(securityEvent.Type, userId);

            if (!options.RecordSecurityEvents)
                return;
            await using var scope = scopes.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<AuthWayDbContext<TKey>>() is not { } db)
                return;
            db.SecurityEvents.Add(new DbSecurityEvent
            {
                Id = Guid.CreateVersion7(),
                Time = DateTime.UtcNow,
                Type = Text.Cut(securityEvent.Type, 64)!,
                UserId = Text.Cut(securityEvent.UserId, 450),
                UserName = Text.Cut(securityEvent.UserName, 256),
                ActorId = Text.Cut(actorId, 450),
                ActorName = Text.Cut(actorName, 256),
                IpAddress = client.IpAddress(context),
                UserAgent = client.UserAgent(context),
                Details = details is { Count: > 0 } ? JsonSerializer.Serialize(details) : null,
            });
            // Not cancelled with the request: what happened has happened, also when the client went away.
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogError(e, "The security event {Type} of the user {UserId} was not recorded.", securityEvent.Type, securityEvent.UserId);
        }
    }

    public async Task<EventPage> FindAsync(EventQuery query, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<AuthWayDbContext<TKey>>() is not { } db)
            throw Identity.DirectoryException.NoDatabase();

        var events = db.SecurityEvents.AsNoTracking();
        if (!string.IsNullOrEmpty(query.UserId))
            // What happened to the user and what they did.
            events = events.Where(e => e.UserId == query.UserId || e.ActorId == query.UserId);
        if (!string.IsNullOrEmpty(query.Category))
        {
            var prefix = query.Category + ".";
            events = events.Where(e => e.Type.StartsWith(prefix));
        }
        if (query.From is { } from)
        {
            var utc = from.UtcDateTime;
            events = events.Where(e => e.Time >= utc);
        }
        if (query.To is { } to)
        {
            var utc = to.UtcDateTime;
            events = events.Where(e => e.Time < utc);
        }

        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var total = await events.CountAsync(cancellationToken);
        var items = await events.OrderByDescending(e => e.Time).ThenByDescending(e => e.Id)
            .Skip((Math.Max(query.Page, 1) - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);
        return new EventPage(
            [
                .. items.Select(e => new EventInfo(
                    e.Id, e.Time, e.Type, e.UserId, e.UserName, e.ActorId, e.ActorName, e.IpAddress, e.UserAgent,
                    e.Details is null ? null : JsonSerializer.Deserialize<Dictionary<string, string?>>(e.Details))),
            ],
            total);
    }

    public async Task<Dictionary<string, int[]>> CountByHourAsync(
        string[] types, DateTime from, int hours, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<AuthWayDbContext<TKey>>() is not { } db)
            throw Identity.DirectoryException.NoDatabase();

        // Only the times: grouping by hour is written differently on every database.
        var to = from.AddHours(hours);
        var events = await db.SecurityEvents.AsNoTracking()
            .Where(e => types.Contains(e.Type) && e.Time >= from && e.Time < to)
            .Select(e => new { e.Type, e.Time })
            .ToListAsync(cancellationToken);
        var counts = types.ToDictionary(t => t, _ => new int[hours]);
        foreach (var e in events)
            counts[e.Type][Math.Clamp((int)((e.Time - from).TotalHours), 0, hours - 1)]++;
        return counts;
    }
}

internal interface IEventDirectory
{
    Task<EventPage> FindAsync(EventQuery query, CancellationToken cancellationToken);

    /// <summary>How many events of each type there were in each hour, from <paramref name="from"/>, the oldest first.</summary>
    Task<Dictionary<string, int[]>> CountByHourAsync(string[] types, DateTime from, int hours, CancellationToken cancellationToken);
}

/// <param name="Category">The first part of the type, e.g. <c>signin</c>.</param>
internal sealed record EventQuery(
    string? UserId, string? Category, DateTimeOffset? From, DateTimeOffset? To, int Page, int PageSize);

internal sealed record EventInfo(
    Guid Id, DateTime Time, string Type, string? UserId, string? UserName, string? ActorId, string? ActorName,
    string? IpAddress, string? UserAgent, Dictionary<string, string?>? Details);

internal sealed record EventPage(EventInfo[] Items, int Total);
