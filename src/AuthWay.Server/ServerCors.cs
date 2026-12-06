using Kododo.AuthWay.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;

namespace Kododo.AuthWay.Server;

/// <summary>The sites whose scripts may use the server: those that applications without a secret come back to.</summary>
internal sealed class ServerOrigins(IServiceScopeFactory scopes, TimeProvider time)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _lock = new(1);
    private volatile Loaded? _loaded;
    private int _version;

    /// <summary>Applications changed here. Other instances follow within a minute.</summary>
    public void Invalidate()
    {
        Interlocked.Increment(ref _version);
        _loaded = null;
    }

    public async Task<bool> ContainsAsync(string origin, CancellationToken cancellationToken)
    {
        if (_loaded is { } loaded && IsFresh(loaded))
            return loaded.Origins.Contains(origin);
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_loaded is { } meanwhile && IsFresh(meanwhile))
                return meanwhile.Origins.Contains(origin);
            var version = Volatile.Read(ref _version);
            var now = new Loaded(await LoadAsync(cancellationToken), time.GetUtcNow());
            // Not when it may already be old.
            if (version == Volatile.Read(ref _version))
                _loaded = now;
            return now.Origins.Contains(origin);
        }
        finally
        {
            _lock.Release();
        }
    }

    private bool IsFresh(Loaded loaded) => time.GetUtcNow() - loaded.At < Fresh;

    private async Task<HashSet<string>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var applications = await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>()
            .Set<OpenIddictEntityFrameworkCoreApplication<Guid>>().AsNoTracking()
            .Where(a => a.ClientType == OpenIddictConstants.ClientTypes.Public)
            .ToListAsync(cancellationToken);
        var origins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var application in applications)
        {
            if ((await manager.GetPropertiesAsync(application, cancellationToken)).ContainsKey(ServerApps.Disabled))
                continue;
            foreach (var text in await manager.GetRedirectUrisAsync(application, cancellationToken))
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                    origins.Add(OriginOf(uri));
        }
        return origins;
    }

    /// <summary>As browsers write it.</summary>
    private static string OriginOf(Uri uri) =>
        $"{uri.Scheme}://{(uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost.ToLowerInvariant())}"
        + (uri.IsDefaultPort ? "" : $":{uri.Port}");

    private sealed record Loaded(HashSet<string> Origins, DateTimeOffset At);
}

/// <summary>
/// Lets scripts of other sites call the server (CORS). Before everything else, as the engine answers in the
/// authentication. Cookies are never allowed, so a script gets nothing it has no token for.
/// </summary>
internal sealed class ServerCors(ServerOptions options, ServerOrigins origins) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(HandleAsync);
        next(app);
    };

    private async Task HandleAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        if (Find(request.PathBase + request.Path) is not { } isPublic)
        {
            await next(context);
            return;
        }

        var origin = request.Headers.Origin.ToString();
        var allowed = isPublic ? "*"
            : origin.Length > 0 && await origins.ContainsAsync(origin, context.RequestAborted) ? origin
            : null;
        // At the end, so that a policy of the application does not add a second one, nor an error page remove it.
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            if (!isPublic)
                headers.Append("Vary", "Origin");
            headers.Remove("Access-Control-Allow-Credentials");
            if (origin.Length == 0 || allowed is null)
            {
                headers.Remove("Access-Control-Allow-Origin");
                return Task.CompletedTask;
            }
            headers.AccessControlAllowOrigin = allowed;
            headers.AccessControlExposeHeaders = "WWW-Authenticate";
            return Task.CompletedTask;
        });

        if (HttpMethods.IsOptions(request.Method) && origin.Length > 0 && request.Headers.ContainsKey("Access-Control-Request-Method"))
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            if (allowed is not null)
            {
                context.Response.Headers.AccessControlAllowMethods = "GET, POST";
                context.Response.Headers.AccessControlAllowHeaders = "Authorization, Content-Type";
                context.Response.Headers.AccessControlMaxAge = "600";
            }
            return;
        }
        await next(context);
    }

    /// <returns>Whether every site may read it; <c>null</c> for what scripts do not call.</returns>
    private bool? Find(PathString path)
    {
        var text = path.Value ?? "";
        var start = new Uri(options.Issuer!).AbsolutePath.TrimEnd('/');
        if (start.Length > 0 && text.StartsWith(start + "/", StringComparison.OrdinalIgnoreCase))
            text = text[start.Length..];
        if (Is("/.well-known/openid-configuration") || Is("/.well-known/oauth-authorization-server") || Is(options.Path + "/keys"))
            return true;
        return Is(options.Path + "/token") || Is(options.Path + "/userinfo") || Is(options.Path + "/permissions") || Is(options.Path + "/revoke")
            ? false
            : null;

        bool Is(string other) => string.Equals(text.TrimEnd('/'), other, StringComparison.OrdinalIgnoreCase);
    }
}
