using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Events;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay.Sessions;

/// <summary>What the session store leaves on the request.</summary>
internal static class SessionItems
{
    private static readonly object CurrentKey = new();
    private static readonly object NewKeyKey = new();

    public static Guid? GetCurrent(HttpContext? context) => context?.Items[CurrentKey] as Guid?;

    public static void SetCurrent(HttpContext? context, Guid id)
    {
        if (context is not null)
            context.Items[CurrentKey] = id;
    }

    /// <summary>The key that replaces one in the cookie about to be written.</summary>
    public static string? GetNewKey(HttpContext? context, string key) =>
        context?.Items[NewKeyKey] is (string old, string replacement) && old == key ? replacement : null;

    public static void SetNewKey(HttpContext context, string old, string replacement) =>
        context.Items[NewKeyKey] = (old, replacement);
}

internal static class SessionTickets
{
    public static IDataProtector Protector(IDataProtectionProvider protection) =>
        protection.CreateProtector("Kododo.AuthWay.Sessions", "v1");

    public static string? FindId(IDataProtector protector, byte[] ticket)
    {
        try
        {
            return SessionId.Of(TicketSerializer.Default.Deserialize(protector.Unprotect(ticket))?.Properties);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>An administrator acts as the user in it.</summary>
    public static bool IsImpersonation(IDataProtector protector, byte[] ticket)
    {
        try
        {
            return ImpersonationTicket.Is(TicketSerializer.Default.Deserialize(protector.Unprotect(ticket))?.Properties);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}

/// <summary>
/// The cookie's tickets in the database. The cookie holds only a random key; the database holds its hash and the
/// ticket, protected, so a copy of the database opens no sessions. Read on every request, so that a revoked session
/// ends at once on every instance.
/// </summary>
internal sealed class SessionStore<TKey>(
    IServiceScopeFactory scopes,
    IDataProtectionProvider protection,
    IOptions<IdentityOptions> identity,
    ClientDetails client,
    ILogger<SessionStore<TKey>> logger) : ITicketStore
{
    private static readonly TimeSpan LastSeenPrecision = TimeSpan.FromMinutes(1);

    private readonly IDataProtector _protector = SessionTickets.Protector(protection);

    public Task<string> StoreAsync(AuthenticationTicket ticket) => StoreAsync(ticket, null, CancellationToken.None);

    Task<string> ITicketStore.StoreAsync(AuthenticationTicket ticket, HttpContext httpContext, CancellationToken cancellationToken) =>
        StoreAsync(ticket, httpContext, cancellationToken);

    public Task RenewAsync(string key, AuthenticationTicket ticket) => RenewAsync(key, ticket, null, CancellationToken.None);

    Task ITicketStore.RenewAsync(string key, AuthenticationTicket ticket, HttpContext httpContext, CancellationToken cancellationToken) =>
        RenewAsync(key, ticket, httpContext, cancellationToken);

    public Task<AuthenticationTicket?> RetrieveAsync(string key) => RetrieveAsync(key, null, CancellationToken.None);

    Task<AuthenticationTicket?> ITicketStore.RetrieveAsync(string key, HttpContext httpContext, CancellationToken cancellationToken) =>
        RetrieveAsync(key, httpContext, cancellationToken);

    public async Task RemoveAsync(string key)
    {
        await using var scope = scopes.CreateAsyncScope();
        var hash = Hash(key);
        await Context(scope).Sessions.Where(s => s.KeyHash == hash).ExecuteDeleteAsync();
    }

    private async Task<string> StoreAsync(AuthenticationTicket ticket, HttpContext? context, CancellationToken cancellationToken)
    {
        var userId = UserId(ticket.Principal);
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var now = DateTime.UtcNow;
        var session = new DbSession<TKey>
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            KeyHash = Hash(key),
            Ticket = Protect(ticket),
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = ExpiresAt(ticket),
            IpAddress = client.IpAddress(context),
            UserAgent = client.UserAgent(context),
        };

        await using var scope = scopes.CreateAsyncScope();
        var db = Context(scope);
        db.Sessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        SessionItems.SetCurrent(context, session.Id);
        return key;
    }

    private async Task RenewAsync(
        string key, AuthenticationTicket ticket, HttpContext? context, CancellationToken cancellationToken)
    {
        var userId = UserId(ticket.Principal);
        var hash = Hash(key);
        await using var scope = scopes.CreateAsyncScope();
        var db = Context(scope);

        // Someone else signs in over this session. Whoever knows the old cookie must not be signed in with them, so
        // the session gets a new key (see SessionTicketFormat).
        var owner = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.KeyHash == hash, cancellationToken);
        if (owner is not null && !EqualityComparer<TKey>.Default.Equals(owner.UserId, userId))
        {
            if (context is null)
                throw new InvalidOperationException("A session can change its user only during a request.");
            await db.Sessions.Where(s => s.KeyHash == hash).ExecuteDeleteAsync(cancellationToken);
            SessionItems.SetNewKey(context, key, await StoreAsync(ticket, context, cancellationToken));
            return;
        }

        // Only a session that is still there: renewing must not bring back one that was revoked meanwhile.
        var data = Protect(ticket);
        var expiresAt = ExpiresAt(ticket);
        await db.Sessions.Where(s => s.KeyHash == hash).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.Ticket, data).SetProperty(x => x.ExpiresAt, expiresAt), cancellationToken);
    }

    private async Task<AuthenticationTicket?> RetrieveAsync(string key, HttpContext? context, CancellationToken cancellationToken)
    {
        var hash = Hash(key);
        await using var scope = scopes.CreateAsyncScope();
        var db = Context(scope);
        var session = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.KeyHash == hash, cancellationToken);
        if (session is null)
            return null;

        AuthenticationTicket? ticket;
        try
        {
            ticket = TicketSerializer.Default.Deserialize(_protector.Unprotect(session.Ticket));
        }
        catch (CryptographicException e)
        {
            logger.LogWarning(e, "The session {Session} cannot be read; its user has to sign in again.", session.Id);
            return null;
        }

        var now = DateTime.UtcNow;
        if (now - session.LastSeenAt > LastSeenPrecision)
        {
            var ip = client.IpAddress(context);
            await db.Sessions.Where(s => s.Id == session.Id).ExecuteUpdateAsync(
                s => s.SetProperty(x => x.LastSeenAt, now).SetProperty(x => x.IpAddress, ip), cancellationToken);
        }

        SessionItems.SetCurrent(context, session.Id);
        return ticket;
    }

    private TKey UserId(ClaimsPrincipal principal)
    {
        var id = principal.FindFirst(identity.Value.ClaimsIdentity.UserIdClaimType)?.Value;
        return id is not null && Keys<TKey>.TryParse(id, out var key)
            ? key
            : throw new InvalidOperationException(
                $"AuthWay cannot keep the session: the signed-in principal has no user id of type {typeof(TKey).Name}.");
    }

    private static AuthWayDbContext<TKey> Context(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<AuthWayDbContext<TKey>>();

    private byte[] Protect(AuthenticationTicket ticket) => _protector.Protect(TicketSerializer.Default.Serialize(ticket));

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    private static DateTime ExpiresAt(AuthenticationTicket ticket) =>
        ticket.Properties.ExpiresUtc?.UtcDateTime ?? DateTime.UtcNow.AddDays(14);
}
