using Kododo.AuthWay.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay;

/// <summary>
/// Fluent builder used to configure AuthWay during application startup. An instance is passed to the
/// <c>configure</c> delegate of <c>AddAuthWay</c>.
/// </summary>
public sealed class AuthWayBuilder
{
    internal AuthWayBuilder(IServiceCollection services, IConfiguration configuration, AuthWayTypes types)
    {
        Services = services;
        Configuration = configuration;
        Types = types;
    }

    /// <summary>Settings of AuthWay.</summary>
    public AuthWayOptions Options { get; } = new();

    internal List<PermissionDefinition> Permissions { get; } = [];

    /// <summary>
    /// The application's services, so that extension packages (e.g. <c>AuthWay.UI</c>, <c>AuthWay.PostgreSQL</c>)
    /// can register their own.
    /// </summary>
    public IServiceCollection Services { get; }

    /// <summary>The application's configuration.</summary>
    public IConfiguration Configuration { get; }

    /// <summary>The user, role and key types AuthWay works with.</summary>
    public AuthWayTypes Types { get; }

    /// <summary>
    /// When AuthWay keeps the users itself (<c>AddAuthWay</c> without types): ASP.NET Core Identity for
    /// <see cref="Identity.AuthWayUser"/>, to configure it further, e.g. <c>Identity.AddDefaultUI()</c>.
    /// <c>null</c> when the application brings its own Identity.
    /// </summary>
    public IdentityBuilder? Identity { get; internal set; }

    internal Action<IServiceProvider, DbContextOptionsBuilder, string>? Database { get; private set; }

    internal Action<DbContextOptionsBuilder>? ServerModel { get; set; }

    internal List<Action<IServiceCollection>> AfterDatabase { get; } = [];

    /// <summary>
    /// Keeps AuthWay's tables in a database, used by the storage packages (e.g. <c>UsePostgreSql</c>). The delegate
    /// chooses the EF Core provider and must point it at the assembly with AuthWay's migrations for it, with the
    /// migrations history table it is given, in the <c>authway</c> schema. The tables are brought up to date when the
    /// application starts.
    /// </summary>
    /// <param name="configure">
    /// Configures the options of one of AuthWay's EF Core contexts; the string is the name of its migrations history
    /// table.
    /// </param>
    /// <returns>The same builder instance for method chaining.</returns>
    public AuthWayBuilder UseDatabase(Action<IServiceProvider, DbContextOptionsBuilder, string> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        if (Database is not null)
            throw new InvalidOperationException("AuthWay already has a database; choose one storage package.");

        Database = configure;
        return this;
    }

    /// <summary>
    /// Defines permissions from the string constants of a class and of the classes nested in it. Each class is a
    /// heading in the panel; <see cref="PermissionGroupAttribute"/> and <see cref="PermissionAttribute"/> give titles
    /// and descriptions.
    /// </summary>
    /// <param name="constants">The class with the constants; it may be static.</param>
    /// <returns>The same builder instance for method chaining.</returns>
    /// <example>
    /// <code>
    /// public static class Permissions
    /// {
    ///     [PermissionGroup("Orders")]
    ///     public static class Orders
    ///     {
    ///         [Permission("Edit orders")]
    ///         public const string Edit = "orders.edit";
    ///     }
    /// }
    ///
    /// x.AddPermissions(typeof(Permissions));
    /// </code>
    /// </example>
    public AuthWayBuilder AddPermissions(Type constants)
    {
        ArgumentNullException.ThrowIfNull(constants);
        foreach (var permission in PermissionConstants.Read(constants))
            Add(permission);
        return this;
    }

    /// <summary>Defines permissions.</summary>
    /// <param name="permissions">The permissions.</param>
    /// <returns>The same builder instance for method chaining.</returns>
    public AuthWayBuilder AddPermissions(params PermissionDefinition[] permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        foreach (var permission in permissions)
            Add(permission);
        return this;
    }

    /// <summary>
    /// Gives a role every permission, also those added later, e.g. to the administrators, who then give the others
    /// theirs. Holds also for a user who has the role from a group.
    /// </summary>
    /// <param name="role">The name of the role.</param>
    /// <returns>The same builder instance for method chaining.</returns>
    public AuthWayBuilder GrantAllPermissionsTo(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        Options.RolesWithAllPermissions.Add(role.Trim());
        return this;
    }

    /// <summary>
    /// Keeps the sessions of Identity's application cookie in the database. The panel lists them and can end them, and
    /// an ended session is signed out at once. Needs a storage package. Each signed-in request reads its session.
    /// </summary>
    /// <returns>The same builder instance for method chaining.</returns>
    public AuthWayBuilder AddSessions()
    {
        Options.SessionsEnabled = true;
        return this;
    }

    private void Add(PermissionDefinition permission)
    {
        PermissionNames.Validate(permission.Name);
        if (Permissions.Any(p => PermissionNames.Comparer.Equals(p.Name, permission.Name)))
            throw new InvalidOperationException($"The permission {permission.Name} is defined twice.");
        Permissions.Add(permission);
    }
}

/// <summary>The user, role and key types AuthWay works with, as given to <c>AddAuthWay</c>.</summary>
/// <param name="User">The Identity user type, e.g. <c>IdentityUser</c> or the application's own <c>AppUser</c>.</param>
/// <param name="Role">The Identity role type, e.g. <c>IdentityRole</c>.</param>
/// <param name="Key">The type of the user's key, e.g. <c>string</c>, <c>Guid</c> or <c>int</c>.</param>
/// <param name="Managed">AuthWay keeps the Identity tables itself.</param>
public sealed record AuthWayTypes(Type User, Type Role, Type Key, bool Managed);
