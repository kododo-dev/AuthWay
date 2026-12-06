using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Events;
using Kododo.AuthWay.Groups;
using Kododo.AuthWay.Identity;
using Kododo.AuthWay.Sessions;
using Kododo.AuthWay.Settings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay;

/// <summary>Extension methods for registering AuthWay with the application host.</summary>
public static class HostApplicationBuilderExtensions
{
    /// <summary>
    /// Registers AuthWay for an application that has no users yet: AuthWay keeps them itself, as
    /// <see cref="AuthWayUser"/> and <see cref="AuthWayRole"/> with <c>Guid</c> keys, in the <c>authway</c> schema of
    /// the database chosen with a storage package. ASP.NET Core Identity is registered for them, with roles, the
    /// sign-in manager and the default token providers; the application adds the authentication cookies, e.g.
    /// <c>services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies()</c>.
    /// </summary>
    /// <param name="builder">The host application builder.</param>
    /// <param name="configure">Configures AuthWay; it must choose a storage package, e.g. <c>UsePostgreSql</c>.</param>
    /// <example>
    /// <code>
    /// builder.AddAuthWay(x =>
    /// {
    ///     x.UsePostgreSql(connectionString);
    ///     x.AddUiEditor();
    /// });
    /// </code>
    /// </example>
    public static AuthWayBuilder AddAuthWay(this IHostApplicationBuilder builder, Action<AuthWayBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var authWay = Begin(builder, new AuthWayTypes(typeof(AuthWayUser), typeof(AuthWayRole), typeof(Guid), Managed: true));
        // The default token providers protect their tokens; a web host registers this already, others may not.
        builder.Services.AddDataProtection();
        authWay.Identity = builder.Services
            .AddIdentityCore<AuthWayUser>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
            .AddRoles<AuthWayRole>()
            .AddEntityFrameworkStores<AuthWayIdentityDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders();
        // The migrations are for schema version 3; Identity takes the version from these options.
        builder.Services.PostConfigure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3);

        configure(authWay);

        if (authWay.Database is not { } database)
            throw new InvalidOperationException(
                "AuthWay keeps the users itself here, so it needs a database: choose a storage package, e.g. UsePostgreSql.");

        builder.Services.AddDbContext<AuthWayIdentityDbContext>((services, options) =>
            database(services, options, AuthWayIdentityDbContext.HistoryTable));
        End<AuthWayUser, AuthWayRole, Guid>(authWay);
        return authWay;
    }

    /// <summary>
    /// Registers AuthWay for an application with ASP.NET Core Identity of its own, whose users have a <c>string</c>
    /// key and whose roles, if any, are <see cref="IdentityRole"/>.
    /// </summary>
    /// <typeparam name="TUser">The application's Identity user type.</typeparam>
    /// <param name="builder">The host application builder.</param>
    /// <param name="configure">Optional delegate configuring AuthWay and its extension packages.</param>
    public static AuthWayBuilder AddAuthWay<TUser>(
        this IHostApplicationBuilder builder,
        Action<AuthWayBuilder>? configure = null)
        where TUser : IdentityUser<string> =>
        builder.AddAuthWay<TUser, IdentityRole, string>(configure);

    /// <summary>
    /// Registers AuthWay for an application with ASP.NET Core Identity of its own, whose users have a key of type
    /// <typeparamref name="TKey"/> and whose roles, if any, are <see cref="IdentityRole{TKey}"/>.
    /// </summary>
    /// <typeparam name="TUser">The application's Identity user type.</typeparam>
    /// <typeparam name="TKey">The type of the user's key, e.g. <c>Guid</c> or <c>int</c>.</typeparam>
    /// <param name="builder">The host application builder.</param>
    /// <param name="configure">Optional delegate configuring AuthWay and its extension packages.</param>
    public static AuthWayBuilder AddAuthWay<TUser, TKey>(
        this IHostApplicationBuilder builder,
        Action<AuthWayBuilder>? configure = null)
        where TUser : IdentityUser<TKey>
        where TKey : IEquatable<TKey> =>
        builder.AddAuthWay<TUser, IdentityRole<TKey>, TKey>(configure);

    /// <summary>
    /// Registers AuthWay for an application with ASP.NET Core Identity of its own: AuthWay works with its
    /// <see cref="UserManager{TUser}"/> and <see cref="RoleManager{TRole}"/> and keeps only its own tables, in the
    /// <c>authway</c> schema. Without roles in the application's Identity the panel shows no roles.
    /// </summary>
    /// <typeparam name="TUser">The application's Identity user type.</typeparam>
    /// <typeparam name="TRole">The application's Identity role type.</typeparam>
    /// <typeparam name="TKey">The type of the user's key, e.g. <c>string</c>, <c>Guid</c> or <c>int</c>.</typeparam>
    /// <param name="builder">The host application builder.</param>
    /// <param name="configure">Optional delegate configuring AuthWay and its extension packages.</param>
    /// <example>
    /// <code>
    /// builder.Services.AddIdentity&lt;AppUser, AppRole&gt;().AddEntityFrameworkStores&lt;AppDbContext&gt;();
    /// builder.AddAuthWay&lt;AppUser, AppRole, Guid&gt;(x =>
    /// {
    ///     x.UsePostgreSql(connectionString);
    ///     x.AddUiEditor();
    /// });
    /// </code>
    /// </example>
    public static AuthWayBuilder AddAuthWay<TUser, TRole, TKey>(
        this IHostApplicationBuilder builder,
        Action<AuthWayBuilder>? configure = null)
        where TUser : IdentityUser<TKey>
        where TRole : IdentityRole<TKey>
        where TKey : IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(builder);

        var authWay = Begin(builder, new AuthWayTypes(typeof(TUser), typeof(TRole), typeof(TKey), Managed: false));
        configure?.Invoke(authWay);
        End<TUser, TRole, TKey>(authWay);
        return authWay;
    }

    private static AuthWayBuilder Begin(IHostApplicationBuilder builder, AuthWayTypes types)
    {
        if (builder.Services.Any(s => s.ServiceType == typeof(AuthWayTypes)))
            throw new InvalidOperationException("AuthWay is already registered; call AddAuthWay once.");

        builder.Services.AddSingleton(types);
        return new AuthWayBuilder(builder.Services, builder.Configuration, types);
    }

    private static void End<TUser, TRole, TKey>(AuthWayBuilder authWay)
        where TUser : IdentityUser<TKey>
        where TRole : IdentityRole<TKey>
        where TKey : IEquatable<TKey>
    {
        var services = authWay.Services;
        services.AddScoped<IUserDirectory, IdentityUserDirectory<TUser, TRole, TKey>>();
        services.AddScoped<IPermissionDirectory, PermissionDirectory<TRole, TKey>>();
        services.AddScoped<IGroupDirectory, GroupDirectory<TUser, TRole, TKey>>();
        services.AddScoped<IGroupAdmin, GroupAdmin<TUser, TRole, TKey>>();

        services.AddSingleton(authWay.Options);
        services.AddSingleton(provider => new PermissionCatalog(authWay.Permissions, provider));
        services.AddSingleton<AccessCache>();
        services.AddSingleton<IAccessReader, AccessReader<TUser, TRole, TKey>>();
        services.AddSingleton<IPermissionChecker, PermissionChecker>();

        services.AddHttpContextAccessor();
        services.AddMetrics();
        services.AddSingleton<ClientDetails>();
        services.AddSingleton<IUserSessions, UserSessions<TKey>>();
        services.AddSingleton<SecurityEventLog<TKey>>();
        services.AddSingleton<ISecurityEvents>(provider => provider.GetRequiredService<SecurityEventLog<TKey>>());
        services.AddSingleton<IEventDirectory>(provider => provider.GetRequiredService<SecurityEventLog<TKey>>());
        services.Replace<UserManager<TUser>, RecordingUserManager<TUser>>();
        services.Replace<SignInManager<TUser>, RecordingSignInManager<TUser>>();
        services.AddHostedService<ManagerCheck<TUser>>();
        services.AddDataProtection();
        services.AddScoped<IReauthentication, Reauthentication<TUser, TKey>>();
        services.AddScoped<IImpersonator, Impersonator<TUser, TKey>>();
        if (authWay.Options.ImpersonationPermission is not null)
            services.AddSingleton<IStartupFilter, ImpersonationRecorder>();

        // The framework's services, if the application adds authentication only later; what AuthWay decorates is there.
        services.AddAuthenticationCore();
        services.Decorate<IAuthenticationService>((provider, inner) =>
            ActivatorUtilities.CreateInstance<RecordedAuthentication>(provider, inner!));

        // Permissions as policies, on top of the application's own policy provider, if any.
        services.AddPermissionPolicies();

        if (authWay.Database is { } database)
        {
            // The context is generic over the key, so are its migrations: GenericMigrationsAssembly closes them.
            services.AddDbContext<AuthWayDbContext<TKey>>((serviceProvider, options) =>
            {
                database(serviceProvider, options, AuthWayDbContext<TKey>.HistoryTable);
                options.ReplaceService<IMigrationsAssembly, GenericMigrationsAssembly>();
            });
            if (authWay.ServerModel is { } serverModel)
                services.AddDbContext<AuthWayServerDbContext>((serviceProvider, options) =>
                {
                    database(serviceProvider, options, AuthWayServerDbContext.HistoryTable);
                    serverModel(options);
                });
            services.AddHostedService<Migrator<TKey>>();
            foreach (var register in authWay.AfterDatabase)
                register(services);
            services.AddSingleton<LoginSettingsStore<TUser, TKey>>();
            services.AddSingleton<ILoginSettings>(provider => provider.GetRequiredService<LoginSettingsStore<TUser, TKey>>());
            services.AddHostedService(provider => provider.GetRequiredService<LoginSettingsStore<TUser, TKey>>());

            // The roles of the user's groups as role claims, after the application's own transformation, if any.
            services.Decorate<IClaimsTransformation>((provider, inner) =>
                new GroupRolesTransformation(
                    provider.GetRequiredService<IAccessReader>(), inner, provider.GetService<IHttpContextAccessor>()));
            services.AddHostedService<TransformationCheck>();
            // A cookie refreshed by the security stamp validator notes the roles too; after the application's handler.
            services.AddOptions<SecurityStampValidatorOptions>().PostConfigure<IAccessReader>((o, access) =>
            {
                var refreshing = o.OnRefreshingPrincipal;
                o.OnRefreshingPrincipal = async context =>
                {
                    if (refreshing is not null)
                        await refreshing(context);
                    if (context.NewPrincipal is { } principal)
                        await StoreRoles.NoteAsync(principal, access);
                };
            });
            services.AddHostedService<Maintenance<TKey>>();

            if (authWay.Options.SessionsEnabled)
            {
                services.AddSingleton<SessionStore<TKey>>();
                services.AddSingleton<IPostConfigureOptions<CookieAuthenticationOptions>, SessionCookies<TKey>>();
            }
        }
        else if (authWay.ServerModel is not null)
        {
            throw new InvalidOperationException("AuthWay's server needs a database: choose a storage package, e.g. UsePostgreSql.");
        }
        else if (authWay.Options.SessionsEnabled)
        {
            throw new InvalidOperationException("AuthWay's sessions need a database: choose a storage package, e.g. UsePostgreSql.");
        }
    }
}
