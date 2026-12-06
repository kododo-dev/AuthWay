using Kododo.AuthWay.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;

namespace Kododo.AuthWay;

/// <summary>
/// Lets in only users with the permission. The same as <c>[Authorize(Policy = "perm:orders.edit")]</c>; with several
/// of these the user needs every one.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute : AuthorizeAttribute
{
    /// <param name="permission">The name of the permission, e.g. <c>orders.edit</c>.</param>
    public RequirePermissionAttribute(string permission) : base(PermissionNames.ToPolicy(permission))
    {
    }
}

/// <summary>Extension methods for requiring permissions on endpoints.</summary>
public static class RequirePermissionExtensions
{
    /// <summary>
    /// Lets in only users with the permissions, all of them. Works on endpoints and groups of them, so also on what
    /// the <c>Use...Way()</c> methods return. The permissions show up in the panel, also when they are not defined
    /// with <c>AddPermissions</c>.
    /// </summary>
    /// <example>
    /// <code>
    /// app.MapPost("/orders", CreateOrder).RequirePermission("orders.edit");
    /// app.UseConfigWay().RequirePermission("configway");
    /// </code>
    /// </example>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, params string[] permissions)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(permissions);
        if (permissions.Length == 0)
            throw new ArgumentException("Name at least one permission.", nameof(permissions));

        return builder.RequireAuthorization(
            permissions.Select(IAuthorizeData (p) => new RequirePermissionAttribute(p)).ToArray());
    }
}
