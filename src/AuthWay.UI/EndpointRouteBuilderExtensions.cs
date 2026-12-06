using Kododo.AuthWay.Groups;
using Kododo.AuthWay.UI.API.Confirm;
using Kododo.AuthWay.UI.API.GetPasskeyRequest;
using Kododo.AuthWay.UI.API.MyGroups;
using Kododo.Reiho.AspNetCore.API;
using Kododo.Way.Shell;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kododo.AuthWay.UI;

/// <summary>Extension methods for mounting the AuthWay admin panel in the ASP.NET Core middleware pipeline.</summary>
public static class EndpointRouteBuilderExtensions
{
    /// <summary>
    /// The panel as a Way.Shell module: <c>SPA/dist</c> is built with the wayModule() preset. It holds user data, so
    /// the shell lists it only for users the Way's own authorization lets in.
    /// </summary>
    internal static readonly WayModule Module =
        new("auth", "Users", typeof(EndpointRouteBuilderExtensions).Assembly, "SPA/dist")
        {
            Names = new Dictionary<string, string> { ["pl"] = "Użytkownicy" },
            Icon = "people",
            IsSensitive = true,
        };

    /// <summary>The page of the administrators of groups, from the same bundle.</summary>
    internal static readonly WayModule GroupsModule =
        new("my-groups", "My groups", typeof(EndpointRouteBuilderExtensions).Assembly, "SPA/dist")
        {
            Names = new Dictionary<string, string> { ["pl"] = "Moje grupy" },
            Icon = "people",
            IsSensitive = true,
        };

    extension(IEndpointRouteBuilder endpoints)
    {
        /// <summary>Mounts the AuthWay admin panel and its API at the specified path, in Way.Shell.</summary>
        /// <param name="path">
        /// The base path of the panel. Defaults to <c>/auth</c>. The API is available at <c>{path}/api</c>.
        /// </param>
        /// <returns>
        /// A <see cref="RouteGroupBuilder"/> for further conventions such as authorization policies. Outside the
        /// Development environment the panel and the API answer <c>403</c> until authorization is required here,
        /// anonymous access is allowed explicitly (<c>AllowAnonymous()</c>) or <c>ShellOptions.AllowAnonymous</c> is set.
        /// </returns>
        /// <example>
        /// <code>
        /// app.UseAuthWay().RequireAuthorization("Admin");
        /// </code>
        /// </example>
        public RouteGroupBuilder UseAuthWay(string path = "/auth")
        {
            var authWayEndpoints = endpoints.MapWay(Module, path).WithMetadata(PanelPermissions.Panel);
            authWayEndpoints.MapGroup("/api").AddEndpointFilter<RouteGroupBuilder, PanelFilter>().MapRequests(typeof(EndpointRouteBuilderExtensions).Assembly);
            return authWayEndpoints;
        }

        /// <summary>
        /// Mounts the page where administrators of groups manage the members of their groups, without the rest of the
        /// panel. Who they are is decided in the panel, on the page of a group; nobody else is let in.
        /// </summary>
        /// <param name="path">The base path of the page. Defaults to <c>/my-groups</c>.</param>
        /// <returns>A <see cref="RouteGroupBuilder"/> for further conventions, e.g. one more policy.</returns>
        /// <example>
        /// <code>
        /// app.UseAuthWayGroups();
        /// </code>
        /// </example>
        public RouteGroupBuilder UseAuthWayGroups(string path = "/my-groups")
        {
            var page = endpoints.MapWay(GroupsModule, path);
            page.RequireAuthorization(GroupAdminRequirement.Policy);
            // Only these, whatever else the panel can do.
            var api = page.MapGroup("/api").AddEndpointFilter<RouteGroupBuilder, GroupAdminFilter>();
            api.Map<GetMyGroups, ManagedGroup[]>();
            api.Map<GetMyGroupMembers, ManagedMemberPage>();
            api.Map<AddMyGroupMember>();
            api.Map<RemoveMyGroupMember>();
            api.Map<MoveMyGroupMember>();
            api.Map<GetPasskeyRequest, PasskeyRequest>();
            api.Map<Confirm>();
            return page;
        }
    }
}
