using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Client;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Kododo.AuthWay;

/// <summary>The names of the authentication schemes of an application that uses an AuthWay server.</summary>
public static class AuthWaySchemes
{
    /// <summary>The cookie of users signed in with <c>AddAuthWaySignIn</c>.</summary>
    public const string Cookie = "AuthWay";

    /// <summary>The way to the server and back.</summary>
    public const string SignIn = "AuthWay.SignIn";

    /// <summary>The access tokens of <c>AddAuthWayApi</c>.</summary>
    public const string Api = "AuthWay.Api";
}

/// <summary>Extension methods that connect an application to an AuthWay server.</summary>
public static class AuthWayClientExtensions
{
    /// <summary>
    /// Makes the application an API that accepts access tokens of an AuthWay server. <c>RequirePermission</c> and
    /// <see cref="IPermissionChecker"/> work as they do at the server.
    /// </summary>
    /// <example>
    /// <code>
    /// builder.AddAuthWayApi(o =>
    /// {
    ///     o.Authority = "https://login.example.com";
    ///     o.Name = "orders";
    /// });
    ///
    /// app.MapPost("/orders", CreateOrder).RequirePermission("orders.edit");
    /// </code>
    /// </example>
    public static IHostApplicationBuilder AddAuthWayApi(this IHostApplicationBuilder builder, Action<AuthWayApiOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new AuthWayApiOptions();
        configure(options);
        options.Validate();
        var services = Begin(builder, options);

        services.AddKeyedSingleton(AuthWaySchemes.Api, (provider, _) => new ClientServer(
            options,
            () => provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(AuthWaySchemes.Api).ConfigurationManager!,
            provider.GetRequiredService<ILogger<ClientServer>>()));
        services.Configure<AuthenticationOptions>(o => o.DefaultScheme ??= AuthWaySchemes.Api);
        services.AddAuthentication().AddJwtBearer(AuthWaySchemes.Api, o =>
        {
            o.Authority = options.Authority;
            o.Audience = options.Name;
            o.RequireHttpsMetadata = !options.AllowHttp;
            o.BackchannelHttpHandler = options.BackchannelHttpHandler;
            o.MapInboundClaims = false;
            o.TokenValidationParameters.NameClaimType = "name";
            o.TokenValidationParameters.RoleClaimType = "role";
            o.TokenValidationParameters.ValidTypes = ["at+jwt"];
            o.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    var server = context.HttpContext.RequestServices.GetRequiredKeyedService<ClientServer>(AuthWaySchemes.Api);
                    context.Principal = ClientIdentity.Add(
                        context.Principal!, ((JsonWebToken)context.SecurityToken).EncodedToken, server);
                    return Task.CompletedTask;
                },
            };
        });
        return builder;
    }

    /// <summary>
    /// Signs users in at an AuthWay server, with a cookie here. With <see cref="MapAuthWaySignIn"/> they are also signed
    /// out here when they sign out at the server.
    /// </summary>
    /// <remarks>
    /// Which sessions ended is kept in <c>IDistributedCache</c>. Register one that all instances share, e.g. Redis, before
    /// this; otherwise it is in the memory of one instance and lost when it restarts.
    /// </remarks>
    /// <example>
    /// <code>
    /// builder.AddAuthWaySignIn(o =>
    /// {
    ///     o.Authority = "https://login.example.com";
    ///     o.ClientId = "shop";
    ///     o.ClientSecret = builder.Configuration["AuthWay:Secret"];
    /// });
    ///
    /// app.MapAuthWaySignIn();
    /// </code>
    /// </example>
    public static IHostApplicationBuilder AddAuthWaySignIn(this IHostApplicationBuilder builder, Action<AuthWaySignInOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new AuthWaySignInOptions();
        configure(options);
        options.Validate();
        var services = Begin(builder, options);

        services.AddDistributedMemoryCache();
        services.TryAddSingleton(TimeProvider.System);
        services.AddKeyedSingleton(AuthWaySchemes.SignIn, (provider, _) => new ClientServer(
            options,
            () => provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(AuthWaySchemes.SignIn).ConfigurationManager!,
            provider.GetRequiredService<ILogger<ClientServer>>()));
        services.AddSingleton<EndedSessions>();
        services.AddSingleton(p => ActivatorUtilities.CreateInstance<ClientTokens>(p, p.GetRequiredKeyedService<ClientServer>(AuthWaySchemes.SignIn)));
        services.AddSingleton(p => ActivatorUtilities.CreateInstance<BackChannel>(p, p.GetRequiredKeyedService<ClientServer>(AuthWaySchemes.SignIn)));

        // Before that of an API in the same application.
        services.Configure<AuthenticationOptions>(o =>
        {
            if (o.DefaultScheme is null or AuthWaySchemes.Api)
                o.DefaultScheme = AuthWaySchemes.Cookie;
        });
        services.AddAuthentication()
            .AddCookie(AuthWaySchemes.Cookie, o =>
            {
                o.Cookie.Name = "AuthWay.Client";
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = Secure(options);
                o.ExpireTimeSpan = options.CookieLifetime;
                o.SlidingExpiration = true;
                o.ForwardDefaultSelector = context =>
                    context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    && context.RequestServices.GetService<AuthWayApiOptions>() is not null
                        ? AuthWaySchemes.Api
                        : null;
                o.Events = new CookieAuthenticationEvents
                {
                    OnValidatePrincipal = context =>
                        context.HttpContext.RequestServices.GetRequiredService<ClientTokens>().ValidateAsync(context),
                    OnRedirectToLogin = context =>
                    {
                        // A script cannot follow to the page of the server.
                        if (IsScript(context.Request))
                        {
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            return Task.CompletedTask;
                        }
                        return context.HttpContext.ChallengeAsync(AuthWaySchemes.SignIn, context.Properties);
                    },
                    OnRedirectToAccessDenied = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return Task.CompletedTask;
                    },
                };
            })
            .AddOpenIdConnect(AuthWaySchemes.SignIn, o =>
            {
                o.SignInScheme = AuthWaySchemes.Cookie;
                o.SignOutScheme = AuthWaySchemes.Cookie;
                o.Authority = options.Authority;
                o.RequireHttpsMetadata = !options.AllowHttp;
                o.BackchannelHttpHandler = options.BackchannelHttpHandler;
                o.ClientId = options.ClientId;
                o.ClientSecret = options.ClientSecret;
                o.ResponseType = OpenIdConnectResponseType.Code;
                o.ResponseMode = OpenIdConnectResponseMode.Query;
                o.UsePkce = true;
                o.SaveTokens = true;
                o.MapInboundClaims = false;
                o.TokenValidationParameters.NameClaimType = "name";
                o.TokenValidationParameters.RoleClaimType = "role";
                o.Scope.Clear();
                foreach (var scope in options.Scopes.Prepend("openid").Distinct())
                    o.Scope.Add(scope);
                // The answer comes as a link, so Lax is enough; and it works without HTTPS.
                foreach (var cookie in new[] { o.CorrelationCookie, o.NonceCookie })
                {
                    cookie.SameSite = SameSiteMode.Lax;
                    cookie.SecurePolicy = Secure(options);
                }
                o.Events.OnAccessDenied = context =>
                {
                    // The user said no; nothing is broken.
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
            });
        return builder;
    }

    /// <summary>
    /// Maps <c>GET login</c> (with <c>returnUrl</c>), <c>POST logout</c>, which signs out here and at the server, and
    /// <c>POST backchannel</c>, which the server calls when a user signs out; below <see cref="AuthWaySignInOptions.Path"/>.
    /// </summary>
    public static IEndpointRouteBuilder MapAuthWaySignIn(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var options = endpoints.ServiceProvider.GetService<AuthWaySignInOptions>()
            ?? throw new InvalidOperationException("Call builder.AddAuthWaySignIn(...) before app.MapAuthWaySignIn().");
        endpoints.MapGet(options.Path + "/login", (HttpContext context, string? returnUrl) => Results.Challenge(
            new AuthenticationProperties { RedirectUri = IsLocal(returnUrl) ? returnUrl : context.Request.PathBase + "/" },
            [AuthWaySchemes.SignIn])).AllowAnonymous();
        endpoints.MapPost(options.Path + "/logout", async (HttpContext context) =>
        {
            // The cookie is Lax, so forms of other sites come without it, but not those of other subdomains of the same site.
            if (!IsSameOrigin(context.Request))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var home = context.Request.PathBase + "/";
            return (await context.AuthenticateAsync(AuthWaySchemes.Cookie)).Succeeded
                ? Results.SignOut(new AuthenticationProperties { RedirectUri = home }, [AuthWaySchemes.Cookie, AuthWaySchemes.SignIn])
                : Results.LocalRedirect(home);
        }).AllowAnonymous().DisableAntiforgery();
        endpoints.MapPost(options.Path + "/backchannel", (Delegate)((HttpContext context) =>
                context.RequestServices.GetRequiredService<BackChannel>().HandleAsync(context)))
            .AllowAnonymous().DisableAntiforgery();
        return endpoints;
    }

    private static IServiceCollection Begin<TOptions>(IHostApplicationBuilder builder, TOptions options)
        where TOptions : AuthWayClientOptions
    {
        var services = builder.Services;
        if (services.Any(s => s.ServiceType == typeof(TOptions)))
            throw new InvalidOperationException("AuthWay: this is called already.");
        var known = services.FirstOrDefault(s => s.ServiceType == typeof(IPermissionChecker) && !s.IsKeyedService);
        if (known is not null && known.ImplementationType != typeof(ClientPermissionChecker))
            throw new InvalidOperationException("AuthWay: an application with AddAuthWay has the users itself; it cannot be a client as well.");
        services.AddSingleton(options);
        if (known is null)
        {
            services.AddSingleton<IPermissionChecker, ClientPermissionChecker>();
            services.AddPermissionPolicies();
        }
        return services;
    }

    private static CookieSecurePolicy Secure(AuthWayClientOptions options) =>
        options.AllowHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;

    private static bool IsScript(HttpRequest request) =>
        request.Headers.XRequestedWith == "XMLHttpRequest"
        || request.Headers["Sec-Fetch-Mode"].ToString() is { Length: > 0 } mode && mode != "navigate";

    /// <summary>Browsers send the origin with every POST, so a request without one does not come from a page.</summary>
    private static bool IsSameOrigin(HttpRequest request) =>
        request.Headers.Origin.ToString() is not { Length: > 0 } origin
        || Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && uri.Host.Equals(request.Host.Host, StringComparison.OrdinalIgnoreCase)
        && (request.Host.Port is { } port ? uri.Port == port : uri.IsDefaultPort);

    private static bool IsLocal(string? url) =>
        url is ['/', ..] && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)
        && !url.Any(char.IsControl);
}
