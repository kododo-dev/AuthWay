using Kododo.AuthWay.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.Sessions;

internal sealed class UserSessions<TKey>(
    IServiceScopeFactory scopes, IHttpContextAccessor http, AuthWayOptions options, IDataProtectionProvider protection,
    IEnumerable<ISessionEnd> ends) : IUserSessions
    where TKey : IEquatable<TKey>
{
    public Task<IReadOnlyList<UserSession>> GetAsync(string userId, CancellationToken cancellationToken) =>
        Use<IReadOnlyList<UserSession>>(userId, [], async (db, key) =>
        {
            var now = DateTime.UtcNow;
            var current = SessionItems.GetCurrent(http.HttpContext);
            var sessions = await db.Sessions.AsNoTracking()
                .Where(s => s.UserId.Equals(key) && s.ExpiresAt > now)
                .OrderByDescending(s => s.LastSeenAt)
                .Select(s => new { s.Id, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.IpAddress, s.UserAgent })
                .ToListAsync(cancellationToken);
            return sessions
                .Select(s => new UserSession(
                    s.Id, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.IpAddress, s.UserAgent, s.Id == current))
                .ToList();
        });

    public Task<bool> RevokeAsync(string userId, Guid sessionId, CancellationToken cancellationToken) =>
        Use(userId, false, async (db, key) =>
        {
            var session = db.Sessions.Where(s => s.Id == sessionId && s.UserId.Equals(key));
            var ticket = ends.Any() ? await session.Select(s => s.Ticket).FirstOrDefaultAsync(cancellationToken) : null;
            if (await session.ExecuteDeleteAsync(cancellationToken) == 0)
                return false;
            if (ticket is not null && SessionTickets.FindId(SessionTickets.Protector(protection), ticket) is { } id)
                foreach (var end in ends)
                    await end.EndAsync([id]);
            return true;
        });

    public async Task<int> RevokeAllAsync(string userId, bool exceptCurrent, CancellationToken cancellationToken)
    {
        var except = exceptCurrent && ends.Any() ? await SessionId.CurrentAsync(http.HttpContext) : null;
        var count = await DeleteAllAsync(userId, exceptCurrent, cancellationToken);
        // Also without sessions on the server: the cookies end when they are next checked.
        foreach (var end in ends)
            await end.EndAllAsync(userId, except);
        return count;
    }

    private Task<int> DeleteAllAsync(string userId, bool exceptCurrent, CancellationToken cancellationToken) =>
        Use(userId, 0, (db, key) =>
        {
            var sessions = db.Sessions.Where(s => s.UserId.Equals(key));
            if (exceptCurrent && SessionItems.GetCurrent(http.HttpContext) is { } current)
                sessions = sessions.Where(s => s.Id != current);
            return sessions.ExecuteDeleteAsync(cancellationToken);
        });

    private async Task<T> Use<T>(string userId, T none, Func<AuthWayDbContext<TKey>, TKey, Task<T>> action)
    {
        if (!options.SessionsEnabled || !Keys<TKey>.TryParse(userId, out var key))
            return none;
        await using var scope = scopes.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AuthWayDbContext<TKey>>(), key);
    }
}
