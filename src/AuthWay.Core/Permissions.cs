using System.Security.Claims;

namespace Kododo.AuthWay;

/// <summary>A permission of the application: something a user may do, e.g. <c>orders.edit</c>.</summary>
/// <param name="Name">The name the code checks; letters, digits and <c>. - _ :</c>, compared without regard to case.</param>
/// <param name="Group">The heading the permission is shown under in the panel.</param>
/// <param name="Title">What the panel calls the permission; its name when not given.</param>
/// <param name="Description">What the permission allows, shown in the panel.</param>
public sealed record PermissionDefinition(string Name, string Group, string? Title = null, string? Description = null);

/// <summary>
/// Marks a class of permission constants, or a class nested in it, with the heading its permissions are shown under;
/// the name of the class when not marked.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class PermissionGroupAttribute(string title) : Attribute
{
    /// <summary>The heading.</summary>
    public string Title { get; } = title;
}

/// <summary>Describes a permission constant for the panel.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class PermissionAttribute(string title) : Attribute
{
    /// <summary>What the panel calls the permission.</summary>
    public string Title { get; } = title;

    /// <summary>What the permission allows.</summary>
    public string? Description { get; set; }
}

/// <summary>
/// Checks what users may do: the permissions of their roles and of the roles of their groups. The answers come from
/// the server, not from the user's cookie, so changes made in the panel apply at once on this instance.
/// </summary>
public interface IPermissionChecker
{
    /// <summary>Whether the signed-in user has the permission.</summary>
    Task<bool> HasPermissionAsync(ClaimsPrincipal user, string permission, CancellationToken cancellationToken = default);

    /// <summary>Whether the user with the id has the permission.</summary>
    Task<bool> HasPermissionAsync(string userId, string permission, CancellationToken cancellationToken = default);

    /// <summary>The permissions of the signed-in user, of those the application knows.</summary>
    Task<IReadOnlyCollection<string>> GetPermissionsAsync(ClaimsPrincipal user, CancellationToken cancellationToken = default);
}
