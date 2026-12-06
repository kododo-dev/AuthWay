using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Kododo.AuthWay.Client;

internal sealed class EndedSessions(IDistributedCache cache, AuthWaySignInOptions options)
{
    /// <summary>Kept as long as a cookie of the session can be alive.</summary>
    public Task AddAsync(string session, CancellationToken cancellationToken) => cache.SetAsync(
        Key(session), [1],
        new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = options.CookieLifetime + TimeSpan.FromHours(1) },
        cancellationToken);

    public async Task<bool> ContainsAsync(string session, CancellationToken cancellationToken) =>
        await cache.GetAsync(Key(session), cancellationToken) is not null;

    /// <summary>
    /// <c>false</c> when a message with this id came before; kept while the message is valid. The cache cannot add a
    /// key only when it is missing, so two copies at the same moment may both pass; that does no harm, as both end the
    /// same session.
    /// </summary>
    public async Task<bool> UseOnceAsync(string messageId, DateTime validTo, CancellationToken cancellationToken)
    {
        var key = "authway:message:" + ClientServer.Hash(messageId);
        if (await cache.GetAsync(key, cancellationToken) is not null)
            return false;
        await cache.SetAsync(
            key, [1],
            new DistributedCacheEntryOptions { AbsoluteExpiration = new DateTimeOffset(validTo, TimeSpan.Zero) + TimeSpan.FromMinutes(5) },
            cancellationToken);
        return true;
    }

    private static string Key(string session) => "authway:ended:" + ClientServer.Hash(session);
}

/// <summary>Looks at the cookie on every request: whether the session goes on, and whether the token needs to be renewed.</summary>
internal sealed class ClientTokens(
    AuthWaySignInOptions options, EndedSessions ended, ClientServer server, TimeProvider time, ILogger<ClientTokens> logger) : IDisposable
{
    private static readonly TimeSpan Early = TimeSpan.FromMinutes(1);

    /// <summary>
    /// After a renewal fails without an answer, nobody tries for a while, then one request tries alone: a server that
    /// hangs would otherwise hold up every request of every user whose token is about to expire.
    /// </summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(15);

    /// <summary>The claims that are read again with every renewed token.</summary>
    private static readonly string[] Renewed = ["name", "preferred_username", "email", "email_verified", "role"];

    /// <summary>
    /// Requests at the same time renew only once, and so does one that comes with the old cookie just after: the server
    /// takes using a refresh token twice for theft.
    /// </summary>
    private readonly MemoryCache _renewals = new(new MemoryCacheOptions());

    private readonly Lock _lock = new();

    private DateTimeOffset? _pausedUntil;

    public async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        if (context.Principal is null)
            return;
        if (context.Principal.FindFirst("sid")?.Value is { } session && await HasEndedAsync(session, context.HttpContext.RequestAborted))
        {
            await RejectAsync(context);
            return;
        }

        var properties = context.Properties;
        var refresh = properties.GetTokenValue("refresh_token");
        if (refresh is { Length: > 0 } && ExpiresAt(properties) is { } expires && expires - time.GetUtcNow() < Early)
        {
            var (tokens, refused) = await RenewOnceAsync(refresh);
            if (refused || tokens is not null && !Use(context, tokens))
            {
                await RejectAsync(context);
                return;
            }
        }

        if (properties.GetTokenValue("access_token") is not { Length: > 0 } token)
            return;
        var expired = ExpiresAt(properties) is { } end && end <= time.GetUtcNow();
        // Without a refresh token an expired one never comes back, so the user simply has no permissions here.
        if (expired && refresh is not { Length: > 0 })
            return;
        context.ReplacePrincipal(ClientIdentity.Add(context.Principal!, token, server, expired));
    }

    private async Task<bool> HasEndedAsync(string session, CancellationToken cancellationToken)
    {
        try
        {
            return await ended.ContainsAsync(session, cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            // Neither letting in a session that may have ended, nor signing everybody out for a short failure.
            logger.LogError(e, "The cache of ended sessions could not be read.");
            throw new BadHttpRequestException("Signing in cannot be checked now.", StatusCodes.Status503ServiceUnavailable, e);
        }
    }

    private static DateTimeOffset? ExpiresAt(AuthenticationProperties properties) =>
        DateTimeOffset.TryParse(properties.GetTokenValue("expires_at"), CultureInfo.InvariantCulture, out var expires) ? expires : null;

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(context.Scheme.Name);
    }

    private bool Use(CookieValidatePrincipalContext context, Tokens tokens)
    {
        var properties = context.Properties;
        JsonWebToken? jwt = null;
        if (tokens.IdToken is { Length: > 0 } text)
        {
            // It comes straight from the server, as the one for a code does.
            jwt = new JsonWebToken(text);
            if (jwt.Subject != context.Principal!.FindFirst("sub")?.Value)
            {
                logger.LogError("The AuthWay server renewed the token of another user.");
                return false;
            }
            properties.UpdateTokenValue("id_token", text);
        }

        properties.UpdateTokenValue("access_token", tokens.AccessToken!);
        if (tokens.RefreshToken is { Length: > 0 } refresh)
            properties.UpdateTokenValue("refresh_token", refresh);
        properties.UpdateTokenValue("expires_at", tokens.ExpiresAt.ToString("o", CultureInfo.InvariantCulture));
        context.ShouldRenew = true;
        if (jwt is null)
            return true;

        var principal = context.Principal!.Clone();
        var identity = (ClaimsIdentity)principal.Identity!;
        foreach (var claim in identity.Claims.Where(c => Renewed.Contains(c.Type)).ToList())
            identity.RemoveClaim(claim);
        identity.AddClaims(jwt.Claims.Where(c => Renewed.Contains(c.Type)).Select(c => new Claim(c.Type, c.Value, c.ValueType, c.Issuer)));
        context.ReplacePrincipal(principal);
        return true;
    }

    private async Task<(Tokens? Tokens, bool Refused)> RenewOnceAsync(string refresh)
    {
        var key = ClientServer.Hash(refresh);
        Task<(Tokens? Tokens, bool Refused)>? renewal;
        lock (_lock)
        {
            if (!_renewals.TryGetValue(key, out renewal))
            {
                var now = time.GetUtcNow();
                if (now < _pausedUntil)
                    return (null, false);
                if (_pausedUntil is not null)
                    _pausedUntil = now + Pause;
                // Not cancelled with the request: others wait for it, too.
                renewal = Task.Run(async () =>
                {
                    var result = await RenewAsync(refresh);
                    lock (_lock)
                        _pausedUntil = result is { Tokens: null, Refused: false } ? time.GetUtcNow() + Pause : null;
                    return result;
                });
                _renewals.Set(key, renewal, TimeSpan.FromMinutes(1));
            }
        }
        var renewed = await renewal!;
        if (renewed is { Tokens: null, Refused: false })
            lock (_lock)
                if (_renewals.TryGetValue(key, out Task<(Tokens? Tokens, bool Refused)>? current) && current == renewal)
                    _renewals.Remove(key);
        return renewed;
    }

    private async Task<(Tokens? Tokens, bool Refused)> RenewAsync(string refresh)
    {
        try
        {
            var metadata = await server.Configuration.GetConfigurationAsync(CancellationToken.None);
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = options.ClientId,
            };
            if (options.ClientSecret is not null)
                form["client_secret"] = options.ClientSecret;
            using var content = new FormUrlEncodedContent(form);
            using var response = await server.Http.PostAsync(metadata.TokenEndpoint, content);
            // The application was turned off or deleted, or its secret is gone: trying again changes nothing.
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return (null, true);
            if (response.StatusCode == HttpStatusCode.BadRequest
                && await response.Content.ReadFromJsonAsync<JsonElement>() is { ValueKind: JsonValueKind.Object } problem
                && problem.TryGetProperty("error", out var error)
                && error.GetString() is "invalid_grant" or "unauthorized_client" or "invalid_client")
                return (null, true);
            response.EnsureSuccessStatusCode();
            var tokens = await response.Content.ReadFromJsonAsync<Tokens>();
            if (tokens?.AccessToken is not { Length: > 0 })
                throw new HttpRequestException("The server sent no token.");
            return (tokens with { ExpiresAt = time.GetUtcNow().AddSeconds(tokens.ExpiresIn) }, false);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The token could not be renewed; a request tries again in {Pause} s.", Pause.TotalSeconds);
            return (null, false);
        }
    }

    public void Dispose() => _renewals.Dispose();

    private sealed record Tokens(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("id_token")] string? IdToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn)
    {
        [JsonIgnore]
        public DateTimeOffset ExpiresAt { get; init; }
    }
}
