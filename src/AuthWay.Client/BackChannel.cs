using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Kododo.AuthWay.Client;

/// <summary>The server says that a user signed out (OpenID Connect Back-Channel Logout).</summary>
internal sealed class BackChannel(
    AuthWaySignInOptions options, ClientServer server, EndedSessions ended, ILogger<BackChannel> logger)
{
    private const string Event = "http://schemas.openid.net/event/backchannel-logout";

    private const int MaxSize = 32 * 1024;

    public async Task<IResult> HandleAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.HasFormContentType || context.Request.ContentLength is null or > MaxSize)
            return Results.BadRequest();
        var token = (await context.Request.ReadFormAsync(context.RequestAborted))["logout_token"].ToString();
        if (token.Length == 0 || await ReadAsync(token, context.RequestAborted) is not { } session)
            return Results.BadRequest();
        // When the cache is down this fails, and the server tries again.
        await ended.AddAsync(session, context.RequestAborted);
        return Results.Ok();
    }

    /// <returns>The session that ended.</returns>
    private async Task<string?> ReadAsync(string token, CancellationToken cancellationToken)
    {
        var result = await ValidateAsync();
        if (result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            // The server may have a new key.
            server.Configuration.RequestRefresh();
            result = await ValidateAsync();
        }
        if (!result.IsValid)
        {
            logger.LogWarning(result.Exception, "A message about signing out was refused.");
            return null;
        }

        var jwt = (JsonWebToken)result.SecurityToken;
        if (!jwt.TryGetPayloadValue<JsonElement>("events", out var events)
            || events.ValueKind != JsonValueKind.Object || !events.TryGetProperty(Event, out _)
            || jwt.TryGetClaim("nonce", out _)
            || !jwt.TryGetClaim("iat", out _)
            || !jwt.TryGetPayloadValue<string>("sid", out var session) || string.IsNullOrEmpty(session))
        {
            logger.LogWarning("A message about signing out was refused: it is not one, or it names no session.");
            return null;
        }
        if (jwt.Id is not { Length: > 0 } id)
        {
            logger.LogWarning("A message about signing out was refused: it has no id.");
            return null;
        }
        if (!await ended.UseOnceAsync(id, jwt.ValidTo, cancellationToken))
        {
            logger.LogWarning("A message about signing out was refused: it came before.");
            return null;
        }
        return session;

        async Task<TokenValidationResult> ValidateAsync()
        {
            var metadata = await server.Configuration.GetConfigurationAsync(cancellationToken);
            return await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
            {
                ValidIssuer = metadata.Issuer,
                ValidAudience = options.ClientId,
                IssuerSigningKeys = metadata.SigningKeys,
                ValidTypes = ["logout+jwt"],
                ClockSkew = TimeSpan.FromMinutes(2),
            });
        }
    }
}
