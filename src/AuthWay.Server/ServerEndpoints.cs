using System.Collections.Immutable;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Events;
using Kododo.AuthWay.Identity;
using Kododo.AuthWay.Sessions;
using Kododo.AuthWay.Settings;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Kododo.AuthWay.Server;

/// <summary>The part of the endpoints that is about users; the engine checks the protocol before and after.</summary>
internal static class ServerEndpoints
{
    /// <summary>In the access tokens of users: how the API learns the permissions.</summary>
    public const string ModeClaim = "authway_permissions";

    /// <summary>Before the id of a client that is a subject itself.</summary>
    public const string ClientPrefix = "client:";

    /// <summary>The session of the user here, for signing out.</summary>
    public const string SessionClaim = "sid";

    public const string PermissionsClaim = "permissions";

    /// <summary>In codes and refresh tokens only, which are encrypted.</summary>
    private const string StampClaim = "authway_stamp";

    /// <summary>Set when the user is sent to sign in again, so that coming back is not the same request once more.</summary>
    private const string AskedParameter = "authway_asked";

    private static readonly TimeSpan AskedFor = TimeSpan.FromMinutes(30);

    private static readonly string Scheme = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;

    public static void Map(IEndpointRouteBuilder endpoints, ServerOptions options)
    {
        var path = options.Path;
        endpoints.MapMethods(path + "/authorize", ["GET", "POST"], AuthorizeAsync).AllowAnonymous().DisableAntiforgery();
        endpoints.MapMethods(path + "/endsession", ["GET", "POST"], EndSessionAsync).AllowAnonymous().DisableAntiforgery();
        endpoints.MapPost(path + "/token", TokenAsync).AllowAnonymous().DisableAntiforgery();
        endpoints.MapMethods(path + "/userinfo", ["GET", "POST"], UserInfoAsync).AllowAnonymous().DisableAntiforgery();
        endpoints.MapGet(path + "/permissions", PermissionsAsync).AllowAnonymous();
    }

    private static async Task<IResult> AuthorizeAsync(
        HttpContext context, ServerOptions options, IAccessReader access, IServerUsers users, IDataProtectionProvider protection,
        IOpenIddictApplicationManager applications, ConnectedApps connected, ServerLogout logout, IServiceProvider services)
    {
        if (context.GetOpenIddictServerResponse()?.Error is { } error)
            return ErrorPage(context, error);
        var request = Request(context);
        if (!string.IsNullOrEmpty(request.Request))
            return Refuse(Errors.RequestNotSupported, "The 'request' parameter is not supported.");
        var signedIn = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (!signedIn.Succeeded || access.FindUser(signedIn.Principal) is not { } found)
            return request.HasPromptValue(PromptValues.None) ? Refuse(Errors.LoginRequired, "The user is not signed in.") : await AskAsync();

        // Tokens would outlive the 30 minutes, and what happens with them would not be recorded.
        if (signedIn.Principal.GetImpersonation() is not null)
            return Refuse(Errors.AccessDenied, "An administrator who acts as another user cannot sign in to other applications.");

        var time = SignInTime.Of(signedIn.Properties!) ?? DateTimeOffset.MinValue;
        var again = request.HasPromptValue(PromptValues.Login) || request.HasPromptValue(PromptValues.SelectAccount);
        if (again && !(AskedAt() is { } asked && time >= asked)
            || request.MaxAge is { } maxAge && DateTimeOffset.UtcNow - time > TimeSpan.FromSeconds(maxAge) && !(AskedAt() is { } before && time >= before))
            return request.HasPromptValue(PromptValues.None) ? Refuse(Errors.LoginRequired, "The user has to sign in again.") : await AskAsync();

        if (await users.FindAsync(found.UserId) is not { } user)
            return Refuse(Errors.AccessDenied, "The user cannot sign in now.");

        if (!TryFindApi(options, request.GetScopes(), out _))
            return OneApi();
        // It may have been deleted since OpenIddict checked it.
        if (await applications.FindByClientIdAsync(request.ClientId!, context.RequestAborted) is not { } app)
            return Refuse(Errors.UnauthorizedClient, "The application no longer exists.");
        var appId = (await applications.GetIdAsync(app, context.RequestAborted))!;
        var mustAsk = request.HasPromptValue(PromptValues.Consent);
        if (mustAsk || !await applications.HasConsentTypeAsync(app, ConsentTypes.Implicit, context.RequestAborted))
        {
            var answer = connected.FindAnswer((string?)request[ConnectedApps.AnswerParameter], user.Id, appId, request.GetScopes());
            if (answer is false)
                return Refuse(Errors.AccessDenied, "The user refused.");
            // Also after a yes: the consent may have been taken back since.
            if (mustAsk && answer is null || !await connected.IsAllowedAsync(user.Id, appId, request.GetScopes(), context.RequestAborted))
            {
                if (request.HasPromptValue(PromptValues.None))
                    return Refuse(Errors.ConsentRequired, "The user has to give consent.");
                if (services.GetService<IAccountSettings>() is not { } account)
                    return Refuse(Errors.ServerError, "Nobody can ask the user for consent here.");
                var name = await applications.GetDisplayNameAsync(app, context.RequestAborted) ?? request.ClientId!;
                var host = Uri.TryCreate(request.RedirectUri, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : null;
                var question = new ConsentQuestion(
                    user.Id, appId, name, host, [.. request.GetScopes()],
                    await BackAsync(ConnectedApps.AnswerParameter));
                return Results.LocalRedirect(QueryHelpers.AddQueryString(
                    context.Request.PathBase + account.Path + "/consent", "ticket", connected.Ask(question)));
            }
        }

        var identity = NewIdentity();
        // Unknown for a cookie from before AuthWay; MinValue would be a time before the year 1.
        if (time != DateTimeOffset.MinValue)
            identity.SetClaim(Claims.AuthenticationTime, time.ToUnixTimeSeconds());
        identity.SetClaim(StampClaim, user.Stamp);
        if (SessionId.Of(signedIn.Properties) is { } session)
        {
            identity.SetClaim(SessionClaim, session);
            try
            {
                await logout.RememberAsync(session, Guid.Parse(appId), user.Id, context.RequestAborted);
            }
            catch (DbUpdateException e)
            {
                // Without it the tokens would not hold, and the application would not hear when the session ends.
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ServerEndpoints))
                    .LogError(e, "The session of a sign-in to {Client} could not be saved.", request.ClientId);
                return Refuse(Errors.TemporarilyUnavailable, "The sign-in could not be saved; try again.");
            }
        }
        return await SignInAsync(context, options, users, identity, user, request.GetScopes());

        async Task<IResult> AskAsync()
        {
            var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var url = QueryHelpers.AddQueryString(
                await BackAsync(AskedParameter), AskedParameter,
                Protector().Protect(now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), AskedFor));
            return Results.Challenge(new AuthenticationProperties { RedirectUri = url }, [IdentityConstants.ApplicationScheme]);
        }

        // The whole request again, after the user did something.
        async Task<string> BackAsync(string without)
        {
            var parameters = context.Request.HasFormContentType ? await context.Request.ReadFormAsync() : context.Request.Query.AsEnumerable();
            return context.Request.PathBase + context.Request.Path + QueryString.Create(parameters.Where(p => p.Key != without));
        }

        DateTimeOffset? AskedAt()
        {
            try
            {
                return (string?)request[AskedParameter] is { Length: > 0 } text
                    ? DateTimeOffset.FromUnixTimeSeconds(long.Parse(Protector().Unprotect(text), CultureInfo.InvariantCulture))
                    : null;
            }
            catch (CryptographicException)
            {
                return null;
            }
        }

        ITimeLimitedDataProtector Protector() =>
            protection.CreateProtector("Kododo.AuthWay.Server.Asked", "v1").ToTimeLimitedDataProtector();
    }

    private static async Task<IResult> TokenAsync(
        HttpContext context, ServerOptions options, IServerUsers users, IOpenIddictApplicationManager applications,
        ServerLogout logout)
    {
        var request = Request(context);
        if (request.IsClientCredentialsGrantType())
        {
            if (!TryFindApi(options, request.GetScopes(), out var api))
                return OneApi();
            var client = NewIdentity();
            // With a prefix: an API must not take it for a user with the same id.
            client.SetClaim(Claims.Subject, ClientPrefix + request.ClientId);
            client.SetScopes(request.GetScopes());
            // The permissions of its roles, the same way as those of users.
            var mode = options.ModeOf(api);
            client.SetClaim(ModeClaim, mode.ToString().ToLowerInvariant());
            client.SetClaims(PermissionsClaim, mode == PermissionMode.Token
                ? [.. await AppPermissionsAsync(applications, users, request.ClientId, api!, context.RequestAborted) ?? []]
                : []);
            Finish(client, options, api);
            return SignIn(client);
        }

        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
            return Refuse(Errors.UnsupportedGrantType, "This grant type is not supported.");

        var ticket = await context.AuthenticateAsync(Scheme);
        if (ticket.Principal is not { } principal
            || await users.FindAsync(principal.GetClaim(Claims.Subject)) is not { } user
            || user.Stamp != (principal.GetClaim(StampClaim) ?? ""))
            return Refuse(Errors.InvalidGrant, "The user has to sign in again.");

        // The session in which the user signed in to the application ended: signed out, or ended in the panel.
        var app = await applications.FindByClientIdAsync(request.ClientId!, context.RequestAborted);
        if (principal.GetClaim(SessionClaim) is { Length: > 0 } session
            && (app is null || await applications.GetIdAsync(app, context.RequestAborted) is not { } appId
                || !await logout.UseAsync(session, Guid.Parse(appId), context.RequestAborted)))
            return Refuse(Errors.InvalidGrant, "The session has ended. The user has to sign in again.");

        // Everything about the user is read again; the rest, such as the authorization, stays.
        var identity = new ClaimsIdentity(principal.Claims, TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        var scopes = request.IsRefreshTokenGrantType() && request.GetScopes() is { Length: > 0 } fewer ? fewer : principal.GetScopes();
        // The application may have lost some since the user signed in.
        var kept = ImmutableArray.CreateBuilder<string>();
        foreach (var scope in scopes)
            if (scope is Scopes.OpenId or Scopes.OfflineAccess
                || app is not null && await applications.HasPermissionAsync(app, Permissions.Prefixes.Scope + scope, context.RequestAborted))
                kept.Add(scope);
        scopes = kept.ToImmutable();
        return await SignInAsync(context, options, users, identity, user, scopes);
    }

    private static async Task<IResult> SignInAsync(
        HttpContext context, ServerOptions options, IServerUsers users, ClaimsIdentity identity, ServerUser user,
        ImmutableArray<string> scopes)
    {
        if (!TryFindApi(options, scopes, out var api))
            return OneApi();
        var mode = options.ModeOf(api);
        var profile = scopes.Contains(Scopes.Profile);
        var email = scopes.Contains(Scopes.Email);
        identity.SetScopes(scopes);
        identity.SetClaim(Claims.Subject, user.Id);
        identity.SetClaim(Claims.Name, profile ? user.Name : null);
        identity.SetClaim(Claims.PreferredUsername, profile ? user.Name : null);
        identity.SetClaim(Claims.Email, email ? user.Email : null);
        identity.SetClaim(Claims.EmailVerified, email && user.Email is not null ? user.EmailConfirmed : (bool?)null);
        identity.SetClaims(Claims.Role, scopes.Contains(Scopes.Roles)
            ? [.. await users.GetRolesAsync(user.Id, context.RequestAborted)]
            : []);
        identity.SetClaim(ModeClaim, mode.ToString().ToLowerInvariant());
        identity.SetClaims(PermissionsClaim, mode == PermissionMode.Token
            ? [.. await users.GetPermissionsAsync(user.Id, api!, context.RequestAborted)]
            : []);
        Finish(identity, options, api);
        return SignIn(identity);
    }

    private static void Finish(ClaimsIdentity identity, ServerOptions options, ServerApi? api)
    {
        identity.SetResources(api is null ? [] : [api.Name]);
        identity.SetAccessTokenLifetime(api?.AccessTokenLifetime ?? options.AccessTokenLifetime);
        identity.SetDestinations(static claim => claim.Type switch
        {
            StampClaim => [],
            ModeClaim or PermissionsClaim => [Destinations.AccessToken],
            Claims.AuthenticationTime or SessionClaim => [Destinations.IdentityToken],
            _ => [Destinations.AccessToken, Destinations.IdentityToken],
        });
    }

    private static async Task<IResult> UserInfoAsync(HttpContext context, IServerUsers users)
    {
        var principal = (await context.AuthenticateAsync(Scheme)).Principal;
        if (principal is null || await users.FindAsync(principal.GetClaim(Claims.Subject)) is not { } user)
            return Results.Challenge(Error(Errors.InvalidToken, "The user cannot sign in now."), [Scheme]);

        var claims = new Dictionary<string, object> { [Claims.Subject] = user.Id };
        if (principal.HasScope(Scopes.Profile) && user.Name is { } name)
        {
            claims[Claims.Name] = name;
            claims[Claims.PreferredUsername] = name;
        }
        if (principal.HasScope(Scopes.Email) && user.Email is { } email)
        {
            claims[Claims.Email] = email;
            claims[Claims.EmailVerified] = user.EmailConfirmed;
        }
        if (principal.HasScope(Scopes.Roles))
            claims[Claims.Role] = await users.GetRolesAsync(user.Id, context.RequestAborted);
        return Results.Json(claims);
    }

    /// <summary>An API asks with the token it was given; it learns only its own permissions of that user.</summary>
    private static async Task<IResult> PermissionsAsync(HttpContext context, ServerOptions options, IServerUsers users)
    {
        var scheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
        var principal = (await context.AuthenticateAsync(scheme)).Principal;
        if (principal?.GetClaim(ModeClaim) is null)
            return Results.Challenge(null, [scheme]);
        context.Response.Headers.CacheControl = "no-store";
        var audiences = principal.GetAudiences();
        var api = options.Current.FirstOrDefault(a => audiences.Contains(a.Name));
        if (api is null || options.ModeOf(api) != PermissionMode.Server)
            return Results.NotFound();
        var subject = principal.GetClaim(Claims.Subject);
        if (subject?.StartsWith(ClientPrefix, StringComparison.Ordinal) == true)
        {
            var applications = context.RequestServices.GetRequiredService<IOpenIddictApplicationManager>();
            return await AppPermissionsAsync(applications, users, subject[ClientPrefix.Length..], api, context.RequestAborted) is { } granted
                ? Results.Json(new { permissions = granted })
                : Results.Challenge(null, [scheme]);
        }
        if (await users.FindAsync(subject) is not { } user)
            return Results.Challenge(null, [scheme]);
        return Results.Json(new { permissions = await users.GetPermissionsAsync(user.Id, api, context.RequestAborted) });
    }

    /// <summary><c>null</c> when the application is gone or turned off.</summary>
    private static async Task<string[]?> AppPermissionsAsync(
        IOpenIddictApplicationManager applications, IServerUsers users, string? clientId, ServerApi api, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(clientId) || await applications.FindByClientIdAsync(clientId, cancellationToken) is not { } app)
            return null;
        var properties = await applications.GetPropertiesAsync(app, cancellationToken);
        if (properties.ContainsKey(ServerApps.Disabled))
            return null;
        return await users.GetAppPermissionsAsync(ServerApps.ReadRoles(properties), api, cancellationToken);
    }

    private static async Task<IResult> EndSessionAsync(
        HttpContext context, IAccessReader access, IOptionsMonitor<CookieAuthenticationOptions> cookies)
    {
        if (context.GetOpenIddictServerResponse()?.Error is { } error)
            return ErrorPage(context, error);
        // Nothing is ended and nobody is sent on, when it is not sure which application asks.
        var request = Request(context);
        var hint = (await context.AuthenticateAsync(Scheme)).Principal?.GetClaim(Claims.Subject);
        if (!string.IsNullOrEmpty(request.IdTokenHint) && hint is null)
            return ErrorPage(context, Errors.InvalidRequest);
        if (hint is null && !string.IsNullOrEmpty(request.PostLogoutRedirectUri) && string.IsNullOrEmpty(request.ClientId))
            return ErrorPage(context, Errors.InvalidRequest);

        var signedIn = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (signedIn.Succeeded && access.FindUser(signedIn.Principal) is { } user)
        {
            if (hint != user.UserId || signedIn.Principal.GetImpersonation() is not null)
            {
                // Any site can send the user here, so the user has to confirm, and then comes back.
                var parameters = context.Request.HasFormContentType ? await context.Request.ReadFormAsync() : context.Request.Query.AsEnumerable();
                var back = context.Request.PathBase + context.Request.Path + QueryString.Create(parameters);
                return Results.LocalRedirect(QueryHelpers.AddQueryString(
                    context.Request.PathBase + cookies.Get(IdentityConstants.ApplicationScheme).LogoutPath, "ReturnUrl", back));
            }
            await context.SignOutAsync(IdentityConstants.ApplicationScheme);
        }
        return Results.SignOut(new AuthenticationProperties { RedirectUri = context.Request.PathBase + "/" }, [Scheme]);
    }

    /// <summary>A token is for one API at most, so that it holds and lives as that API says.</summary>
    private static bool TryFindApi(ServerOptions options, ImmutableArray<string> scopes, out ServerApi? api)
    {
        var apis = scopes.Select(options.ApiOf).OfType<ServerApi>().Distinct().ToList();
        api = apis.Count == 1 ? apis[0] : null;
        return apis.Count <= 1;
    }

    private static OpenIddictRequest Request(HttpContext context) =>
        context.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("This is not a request to the server.");

    private static ClaimsIdentity NewIdentity() =>
        new(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);

    private static IResult SignIn(ClaimsIdentity identity) => Results.SignIn(new ClaimsPrincipal(identity), null, Scheme);

    /// <summary>For the user, when there is no application to send the error to. The details are in the log.</summary>
    private static IResult ErrorPage(HttpContext context, string error) =>
        context.RequestServices.GetService<IAccountSettings>() is { } account
            ? Results.LocalRedirect(QueryHelpers.AddQueryString(context.Request.PathBase + account.Path + "/request-error", "error", error))
            : Results.Text("This sign-in request is not valid. Go back to the application and try again.\n" + error, statusCode: 400);

    private static IResult OneApi() => Refuse(Errors.InvalidScope, "A token is for one API. Ask for the scopes of one at a time.");

    private static IResult Refuse(string error, string description) => Results.Forbid(Error(error, description), [Scheme]);

    private static AuthenticationProperties Error(string error, string description) => new(new Dictionary<string, string?>
    {
        [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
    });
}
