using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Kododo.AuthWay.Sessions;
using Kododo.AuthWay.Settings;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Kododo.AuthWay.Server;

/// <summary>Extension methods for the OpenID Connect server.</summary>
public static class ServerExtensions
{
    /// <summary>
    /// Makes the application an OpenID Connect server: users sign in to other applications with their accounts here, and
    /// APIs accept its tokens. Map it with <see cref="MapAuthWayServer"/>. Needs a storage package, Identity's cookie
    /// and data protection keys kept outside the application.
    /// </summary>
    /// <param name="builder">The AuthWay builder.</param>
    /// <param name="configure">Configures the server.</param>
    /// <returns>The same builder instance for method chaining.</returns>
    public static AuthWayBuilder AddServer(this AuthWayBuilder builder, Action<ServerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var services = builder.Services;
        if (services.Any(s => s.ServiceType == typeof(IOpenIddictApplicationManager) || s.ServiceType == typeof(ServerOptions)))
            throw new InvalidOperationException("The application already has AuthWay's server or OpenIddict.");
        var options = new ServerOptions();
        configure(options);
        options.Validate();

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped(typeof(IServerUsers), typeof(ServerUsers<,>).MakeGenericType(builder.Types.User, builder.Types.Key));
        services.AddSingleton<ConnectedApps>();
        services.AddSingleton<IConnectedApps>(p => p.GetRequiredService<ConnectedApps>());
        services.AddScoped<IServerAdmin, ServerAdmin>();
        services.AddScoped<Authorization.IRoleHolders, AppRoles>();
        services.TryAddSingleton<LogoutHttp>(_ => options.BackchannelHttpHandler is { } handler ? new LogoutHttp(handler) : new LogoutHttp());
        services.AddSingleton<ServerLogout>();
        services.AddSingleton<ISessionEnd>(p => p.GetRequiredService<ServerLogout>());
        services.AddSingleton<ServerOrigins>();
        services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, ServerCors>();
        services.AddSingleton<ServerApis>();
        services.AddSingleton<ServerKeys>();
        services.AddSingleton<IConfigureOptions<OpenIddictServerOptions>>(p => p.GetRequiredService<ServerKeys>());
        services.AddSingleton<IOptionsChangeTokenSource<OpenIddictServerOptions>>(p => p.GetRequiredService<ServerKeys>());
        services.AddSingleton<IOptionsChangeTokenSource<OpenIddictValidationOptions>>(p => p.GetRequiredService<ServerKeys>());

        builder.ServerModel = Model;
        builder.AfterDatabase.Add(s => s.AddHostedService<ServerStart>());
        builder.AfterDatabase.Add(s => s.AddHostedService(p => p.GetRequiredService<ServerApis>()));
        builder.AfterDatabase.Add(s => s.AddHostedService(p => p.GetRequiredService<ServerLogout>()));

        services.AddOpenIddict()
            .AddCore(core => core
                .UseEntityFrameworkCore()
                .UseDbContext<AuthWayServerDbContext>()
                .ReplaceDefaultEntities<Guid>()
                .Services.AddOpenIddict().AddCore(c => c.ReplaceApplicationManager<OpenIddictEntityFrameworkCoreApplication<Guid>, ServerApps>()))
            .AddServer(server =>
            {
                var path = options.Path[1..];
                server.SetIssuer(new Uri(options.Issuer!));
                server.SetAuthorizationEndpointUris(path + "/authorize")
                    .SetTokenEndpointUris(path + "/token")
                    .SetUserInfoEndpointUris(path + "/userinfo")
                    .SetEndSessionEndpointUris(path + "/endsession")
                    .SetRevocationEndpointUris(path + "/revoke")
                    .SetIntrospectionEndpointUris(path + "/introspect")
                    .SetJsonWebKeySetEndpointUris(path + "/keys");
                server.AllowAuthorizationCodeFlow()
                    .AllowRefreshTokenFlow()
                    .AllowClientCredentialsFlow();
                server.RegisterScopes([Scopes.Profile, Scopes.Email, Scopes.Roles]);
                server.RegisterClaims(
                    Claims.Name, Claims.PreferredUsername, Claims.Email, Claims.EmailVerified, Claims.Role, Claims.AuthenticationTime,
                    ServerEndpoints.SessionClaim);
                server.SetAccessTokenLifetime(options.AccessTokenLifetime)
                    .SetIdentityTokenLifetime(TimeSpan.FromMinutes(5))
                    .SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(1))
                    .SetRefreshTokenLifetime(options.RefreshTokenLifetime);
                // The APIs read it themselves.
                server.DisableAccessTokenEncryption();
                // Only S256: "plain" protects nothing.
                server.Configure(o => o.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));

                // The engine puts back the API of the refresh token when there is none now.
                server.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
                    .SetOrder(OpenIddictServerHandlers.RestoreInternalClaims.Descriptor.Order + 1)
                    .UseInlineHandler(context =>
                    {
                        if (context.Principal?.GetScopes().All(s => options.ApiOf(s) is null) is true)
                            context.Principal.SetResources([]);
                        return default;
                    }));

                // AuthorizeAsync refuses it, as a refusal from here would not reach the application.
                server.RemoveEventHandler(OpenIddictServerHandlers.Authentication.ValidateRequestParameter.Descriptor);

                server.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(handler => handler
                    .UseInlineHandler(context =>
                    {
                        // For AuthWay.Client.
                        context.Metadata["authway_permissions_endpoint"] = options.Issuer!.TrimEnd('/') + options.Path + "/permissions";
                        context.Metadata["backchannel_logout_supported"] = true;
                        context.Metadata["backchannel_logout_session_supported"] = true;
                        return default;
                    }));

                var web = server.UseAspNetCore()
                    .EnableErrorPassthrough()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .EnableUserInfoEndpointPassthrough()
                    .EnableEndSessionEndpointPassthrough();
                if (options.AllowHttp)
                    web.DisableTransportSecurityRequirement();
            })
            .AddValidation(validation =>
            {
                validation.UseLocalServer();
                validation.UseAspNetCore();
                // A revoked token ends at once here.
                validation.EnableTokenEntryValidation();
                validation.EnableAuthorizationEntryValidation();
            });
        return builder;
    }

    /// <summary>Maps the endpoints of the server.</summary>
    public static IEndpointRouteBuilder MapAuthWayServer(this IEndpointRouteBuilder endpoints)
    {
        var options = endpoints.ServiceProvider.GetService<ServerOptions>()
            ?? throw new InvalidOperationException("Call AddServer in AddAuthWay first.");
        ServerEndpoints.Map(endpoints, options);
        return endpoints;
    }

    /// <summary>The tables of the engine; also for the migrations.</summary>
    internal static void Model(DbContextOptionsBuilder options) => options.UseOpenIddict<Guid>();
}
