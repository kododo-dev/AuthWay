using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Kododo.AuthWay.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Kododo.AuthWay.Client;

/// <summary>
/// A user from the AuthWay server with the access token; a type of its own, so that claims of other tokens are never
/// taken for permissions.
/// </summary>
internal sealed class ClientIdentity : ClaimsIdentity
{
    public ClientIdentity(ClaimsIdentity other, string token, ClientServer server, bool expired) : base(other)
    {
        Token = token;
        Server = server;
        Expired = expired;
    }

    private ClientIdentity(ClientIdentity other) : base(other)
    {
        Token = other.Token;
        Server = other.Server;
        Expired = other.Expired;
        Loaded = other.Loaded;
    }

    public string Token { get; }

    /// <summary>A website could not renew it yet; what it says may be out of date.</summary>
    public bool Expired { get; }

    public ClientServer Server { get; }

    /// <summary>For this request.</summary>
    public HashSet<string>? Loaded { get; set; }

    public override ClaimsIdentity Clone() => new ClientIdentity(this);

    /// <summary>The principal with the identity from the server replaced by one with the token.</summary>
    public static ClaimsPrincipal Add(ClaimsPrincipal principal, string token, ClientServer server, bool expired = false)
    {
        var first = principal.Identity;
        return new ClaimsPrincipal(
            principal.Identities.Select(i => ReferenceEquals(i, first) ? new ClientIdentity(i, token, server, expired) : i));
    }
}

/// <summary>One AuthWay server, as an API or a website knows it.</summary>
internal sealed class ClientServer(
    AuthWayClientOptions options, Func<IConfigurationManager<OpenIdConnectConfiguration>> configuration, ILogger<ClientServer> logger)
    : IDisposable
{
    /// <summary>In the document of the server about itself.</summary>
    public const string PermissionsEndpoint = "authway_permissions_endpoint";

    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 10_000 });

    public HttpClient Http { get; } = new(
        options.BackchannelHttpHandler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) },
        options.BackchannelHttpHandler is null)
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 1024 * 1024,
    };

    public IConfigurationManager<OpenIdConnectConfiguration> Configuration => configuration();

    public static string Hash(string text) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public async Task<HashSet<string>> GetPermissionsAsync(string token, CancellationToken cancellationToken)
    {
        var jwt = new JsonWebToken(token);
        switch (jwt.TryGetClaim("authway_permissions", out var mode) ? mode.Value : "")
        {
            case "token":
                return jwt.Claims.Where(c => c.Type == "permissions").Select(c => c.Value).ToHashSet(PermissionNames.Comparer);
            case "server":
                break;
            default:
                return [];
        }

        var key = Hash(token);
        if (_cache.TryGetValue(key, out HashSet<string>? cached))
            return cached!;
        var permissions = await AskAsync(token, cancellationToken);
        if (options.PermissionCacheTime > TimeSpan.Zero)
            _cache.Set(key, permissions, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = options.PermissionCacheTime });
        return permissions;
    }

    private async Task<HashSet<string>> AskAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            var metadata = await Configuration.GetConfigurationAsync(cancellationToken);
            if (!metadata.AdditionalData.TryGetValue(PermissionsEndpoint, out var endpoint))
                throw new HttpRequestException("The server does not say where the permissions are; it may be older than this package.");
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint.ToString());
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await Http.SendAsync(request, cancellationToken);
            // The user may no longer sign in, or the token was revoked or ended.
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return [];
            // The mode has just been changed; the next token says so.
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                logger.LogWarning("The AuthWay server does not tell this API the permissions.");
                return [];
            }
            response.EnsureSuccessStatusCode();
            var answer = await response.Content.ReadFromJsonAsync<Answer>(cancellationToken);
            return (answer?.Permissions ?? []).ToHashSet(PermissionNames.Comparer);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            // Not a refusal, which would look as if the user lost the permission.
            logger.LogError(e, "The AuthWay server could not be asked for the permissions.");
            throw new BadHttpRequestException("The permissions cannot be checked now.", StatusCodes.Status503ServiceUnavailable, e);
        }
    }

    public void Dispose()
    {
        _cache.Dispose();
        Http.Dispose();
    }

    private sealed record Answer(string[]? Permissions);
}

internal sealed class ClientPermissionChecker : IPermissionChecker
{
    public async Task<bool> HasPermissionAsync(ClaimsPrincipal user, string permission, CancellationToken cancellationToken) =>
        (await LoadAsync(user, cancellationToken)).Contains(permission);

    public Task<bool> HasPermissionAsync(string userId, string permission, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Only the server knows the permissions of users who are not signed in here.");

    public async Task<IReadOnlyCollection<string>> GetPermissionsAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
        [.. await LoadAsync(user, cancellationToken)];

    private static async Task<HashSet<string>> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (user.Identities.OfType<ClientIdentity>().FirstOrDefault() is not { IsAuthenticated: true } identity)
            return [];
        // Not a refusal, which would look as if the user lost the permission.
        if (identity.Expired)
            throw new BadHttpRequestException("The permissions cannot be checked now.", StatusCodes.Status503ServiceUnavailable);
        return identity.Loaded ??= await identity.Server.GetPermissionsAsync(identity.Token, cancellationToken);
    }
}
