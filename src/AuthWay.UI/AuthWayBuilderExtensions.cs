using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Groups;
using Kododo.Reiho.AspNetCore.API;
using Kododo.Way.Shell;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.UI;

/// <summary>Extension methods for enabling the AuthWay admin panel.</summary>
public static class AuthWayBuilderExtensions
{
    /// <summary>
    /// Enables the AuthWay admin panel by registering its API request handlers and Way.Shell, which the panel runs in.
    /// Call <see cref="EndpointRouteBuilderExtensions.UseAuthWay"/> in the middleware pipeline to mount it; configure
    /// the shell (title, links, user) with <c>services.AddWayShell(o => ...)</c>.
    /// </summary>
    /// <param name="builder">The AuthWay builder.</param>
    /// <param name="configure">Configures the panel.</param>
    /// <returns>The same builder instance for method chaining.</returns>
    public static AuthWayBuilder AddUiEditor(this AuthWayBuilder builder, Action<PanelOptions>? configure = null)
    {
        var options = new PanelOptions();
        configure?.Invoke(options);
        if (options.EditPermission is not null)
            PermissionNames.Validate(options.EditPermission);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<IAdminPermissions, PanelPermissions>();
        builder.Services.AddRequestHandlers(typeof(AuthWayBuilderExtensions).Assembly);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<API.Directory>();
        builder.Services.AddScoped<API.MyGroups.Admin>();
        builder.Services.AddScoped<IAuthorizationHandler, GroupAdminHandler>();
        builder.Services.AddScoped<API.Apps.Server>();
        builder.Services.AddWayShell();
        return builder;
    }
}
