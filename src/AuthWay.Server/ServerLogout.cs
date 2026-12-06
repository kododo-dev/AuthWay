using System.Text.Json;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Sessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Kododo.AuthWay.Server;

/// <summary>Who sends the messages; the tests have their own.</summary>
internal sealed class LogoutHttp(HttpMessageHandler handler) : IDisposable
{
    public LogoutHttp() : this(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
    }

    public HttpClient Client { get; } = new(handler) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 64 * 1024 };

    public void Dispose() => Client.Dispose();
}

/// <summary>
/// OpenID Connect Back-Channel Logout: applications get a signed message when a session ends. The messages wait in the
/// database, so that one is not lost when the application or this instance is down for a while. The sessions in which
/// applications signed in are kept for every application, also one that is not told: its refresh tokens hold only
/// while the session is there.
/// </summary>
internal sealed class ServerLogout(
    IServiceScopeFactory scopes, IOptionsMonitor<OpenIddictServerOptions> server, LogoutHttp http, ISecurityEvents events,
    ServerOptions options, TimeProvider time, ILogger<ServerLogout> logger)
    : BackgroundService, ISessionEnd
{
    /// <summary>On an application: where it wants to be told.</summary>
    public const string Uri = "authway:logout";

    public const string Event = "http://schemas.openid.net/event/backchannel-logout";

    private const int Batch = 50;

    /// <summary>Before each next try; after the last one it is given up.</summary>
    internal static readonly TimeSpan[] Waits =
        [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1), TimeSpan.FromHours(6)];

    /// <summary>Longer than a session that is not used, and than a refresh token.</summary>
    private TimeSpan Forget => TimeSpan.FromDays(60) > options.RefreshTokenLifetime
        ? TimeSpan.FromDays(60)
        : options.RefreshTokenLifetime + TimeSpan.FromDays(1);

    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>Remembers that the user signed in to the application in this session.</summary>
    public async Task RememberAsync(string session, Guid app, string userId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        if (await TouchAsync() > 0)
            return;
        db.Sessions.Add(new DbServerSession { Session = session, App = app, UserId = userId, UsedAt = now });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two at the same time; anything else is thrown again here.
            db.ChangeTracker.Clear();
            if (await TouchAsync() == 0)
                throw;
        }

        Task<int> TouchAsync() => db.Sessions.Where(s => s.Session == session && s.App == app)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now).SetProperty(x => x.UserId, userId), cancellationToken);
    }

    /// <summary>
    /// Marks the session of the application as used; <c>false</c> when it has ended, so that its tokens must not be
    /// renewed.
    /// </summary>
    public async Task<bool> UseAsync(string session, Guid app, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var now = time.GetUtcNow().UtcDateTime;
        return await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Sessions
            .Where(s => s.Session == session && s.App == app)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now), cancellationToken) > 0;
    }

    public Task EndAsync(IReadOnlyCollection<string> sessions) =>
        sessions.Count == 0 ? Task.CompletedTask : QueueAsync(q => q.Where(s => sessions.Contains(s.Session)));

    public Task EndAllAsync(string userId, string? except) =>
        QueueAsync(q => q.Where(s => s.UserId == userId && s.Session != except));

    /// <summary>The application lost access to the accounts of one user, or of all.</summary>
    public Task EndAppAsync(Guid app, string? userId) =>
        QueueAsync(q => q.Where(s => s.App == app && (userId == null || s.UserId == userId)));

    private async Task QueueAsync(Func<IQueryable<DbServerSession>, IQueryable<DbServerSession>> which)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>();
            var found = await which(db.Sessions.AsNoTracking()).ToListAsync();
            if (found.Count == 0)
                return;
            var now = time.GetUtcNow().UtcDateTime;
            db.Logouts.AddRange(found.Select(s => new DbServerLogout
            {
                Id = Guid.CreateVersion7(), App = s.App, UserId = s.UserId, Session = s.Session, CreatedAt = now, NextAt = now,
            }));
            // First this: a message sent twice does no harm, one that is lost does.
            await db.SaveChangesAsync();
            foreach (var session in found)
                await db.Sessions.Where(s => s.Session == session.Session && s.App == session.App).ExecuteDeleteAsync();
            Wake();
        }
        catch (Exception e)
        {
            // Signing out here must work anyway.
            logger.LogError(e, "Other applications were not told that users signed out.");
        }
    }

    private void Wake()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // It is awake already.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var cleaned = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(TimeSpan.FromSeconds(15), stoppingToken);
                while (await SendDueAsync(stoppingToken) == Batch)
                {
                }
                if (time.GetUtcNow() - cleaned > TimeSpan.FromHours(6))
                {
                    cleaned = time.GetUtcNow();
                    var before = cleaned.UtcDateTime - Forget;
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Sessions
                        .Where(s => s.UsedAt < before).ExecuteDeleteAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
            catch (Exception e)
            {
                logger.LogError(e, "The messages about signing out were not sent; the next try is in 15 seconds.");
            }
        }
    }

    /// <returns>How many were due.</returns>
    internal async Task<int> SendDueAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        List<DbServerLogout> due;
        await using (var scope = scopes.CreateAsyncScope())
            due = await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Logouts.AsNoTracking()
                .Where(l => l.NextAt <= now).OrderBy(l => l.NextAt).Take(Batch).ToListAsync(cancellationToken);
        await Parallel.ForEachAsync(
            due, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (logout, token) => await SendAsync(logout, token));
        return due.Count;
    }

    private async Task SendAsync(DbServerLogout logout, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>();
        var mine = db.Logouts.Where(l => l.Id == logout.Id);
        // Another instance may be at it. The last wait is only to notice one that stopped in the middle.
        var next = time.GetUtcNow().UtcDateTime + Waits[Math.Min(logout.Tries, Waits.Length - 1)];
        if (await mine.Where(l => l.Tries == logout.Tries).ExecuteUpdateAsync(
                l => l.SetProperty(x => x.Tries, logout.Tries + 1).SetProperty(x => x.NextAt, next), cancellationToken) == 0)
            return;

        var apps = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        if (await apps.FindByIdAsync(logout.App.ToString(), cancellationToken) is not { } app
            || FindUri(await apps.GetPropertiesAsync(app, cancellationToken)) is not { } uri)
        {
            await mine.ExecuteDeleteAsync(cancellationToken);
            return;
        }

        var clientId = (await apps.GetClientIdAsync(app, cancellationToken))!;
        string failure;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new FormUrlEncodedContent([new("logout_token", CreateToken(logout, clientId))]),
            };
            using var response = await http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                await mine.ExecuteDeleteAsync(cancellationToken);
                return;
            }
            failure = $"it answered {(int)response.StatusCode}";
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && e is HttpRequestException or TaskCanceledException)
        {
            failure = e.Message;
        }

        if (logout.Tries + 1 < Waits.Length)
        {
            logger.LogInformation("{Client} was not told that a user signed out ({Failure}); it is tried again.", clientId, failure);
            return;
        }
        logger.LogWarning("{Client} was not told that a user signed out ({Failure}); it is given up.", clientId, failure);
        await mine.ExecuteDeleteAsync(cancellationToken);
        await events.RecordAsync(new SecurityEvent(
            SecurityEventTypes.AppLogoutFailed, logout.UserId, null,
            new Dictionary<string, string?> { ["app"] = await apps.GetDisplayNameAsync(app, cancellationToken) ?? clientId }), cancellationToken);
    }

    /// <summary>Made when it is sent, as it is valid for a short time.</summary>
    private string CreateToken(DbServerLogout logout, string clientId)
    {
        var options = server.CurrentValue;
        var now = time.GetUtcNow().UtcDateTime;
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = "logout+jwt",
            Issuer = options.Issuer!.AbsoluteUri,
            Audience = clientId,
            IssuedAt = now,
            Expires = now.AddMinutes(2),
            SigningCredentials = options.SigningCredentials[0],
            Claims = new Dictionary<string, object>
            {
                [Claims.Subject] = logout.UserId,
                [Claims.JwtId] = Guid.NewGuid().ToString("N"),
                ["sid"] = logout.Session,
                ["events"] = JsonSerializer.SerializeToElement(new Dictionary<string, object> { [Event] = new { } }),
            },
        });
    }

    public static string? FindUri(IReadOnlyDictionary<string, JsonElement> properties) =>
        properties.TryGetValue(Uri, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static void SetUri(IDictionary<string, JsonElement> properties, string? uri)
    {
        if (string.IsNullOrEmpty(uri))
            properties.Remove(Uri);
        else
            properties[Uri] = JsonSerializer.SerializeToElement(uri);
    }
}
