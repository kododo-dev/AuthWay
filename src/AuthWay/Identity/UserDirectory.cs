using System.Security.Claims;

namespace Kododo.AuthWay.Identity;

/// <summary>
/// The users and roles of the application as the panel sees them, over ASP.NET Core Identity. Not generic: ids are
/// strings, as Identity's own <c>FindByIdAsync</c> takes them, whatever the type of the key.
/// </summary>
internal interface IUserDirectory
{
    DirectoryCapabilities Capabilities { get; }

    /// <summary>The id of the signed-in user, to keep administrators from locking or deleting themselves.</summary>
    string? GetUserId(ClaimsPrincipal principal);

    Task<UserPage> FindUsersAsync(UserQuery query, CancellationToken cancellationToken);

    Task<UserDetails?> GetUserAsync(string id, CancellationToken cancellationToken);

    Task<string> CreateUserAsync(NewUser user, CancellationToken cancellationToken);

    Task UpdateUserAsync(string id, UserChanges changes, CancellationToken cancellationToken);

    /// <summary>Locks the user out until <paramref name="until"/>, or for good when it is <c>null</c>.</summary>
    Task LockAsync(string id, DateTimeOffset? until, CancellationToken cancellationToken);

    Task UnlockAsync(string id, CancellationToken cancellationToken);

    /// <summary>Turns two-factor authentication off and forgets the authenticator app, e.g. when the phone is lost.</summary>
    Task ResetTwoFactorAsync(string id, CancellationToken cancellationToken);

    Task DeleteUserAsync(string id, CancellationToken cancellationToken);

    Task SetRolesAsync(string id, string[] roles, CancellationToken cancellationToken);

    Task RevokeSessionAsync(string id, Guid sessionId, CancellationToken cancellationToken);

    Task SignOutEverywhereAsync(string id, CancellationToken cancellationToken);

    Task<RoleSummary[]> GetRolesAsync(CancellationToken cancellationToken);

    Task<string> CreateRoleAsync(string name, CancellationToken cancellationToken);

    Task RenameRoleAsync(string id, string name, CancellationToken cancellationToken);

    Task DeleteRoleAsync(string id, CancellationToken cancellationToken);
}

/// <summary>What the application's Identity stores support; the panel hides what they do not.</summary>
/// <param name="Managed">AuthWay keeps the Identity tables itself (<c>AddAuthWay</c> without types).</param>
internal record DirectoryCapabilities(
    string UserType,
    string KeyType,
    bool Managed,
    bool ListUsers,
    bool Roles,
    bool Lockout,
    bool Email,
    bool Phone,
    bool TwoFactor,
    bool Logins,
    bool Claims,
    bool Passwords,
    bool Groups,
    bool Permissions,
    int MaxGroupDepth,
    bool Sessions,
    bool SecurityStamp,
    bool Events,
    bool AccountPages,
    bool SendEmails);

internal static class UserFilters
{
    public const string All = "all";
    public const string Locked = "locked";
    public const string Unconfirmed = "unconfirmed";

    /// <summary>Locked or with an email that is not confirmed.</summary>
    public const string Attention = "attention";
}

/// <param name="Filter">One of <see cref="UserFilters"/>.</param>
/// <param name="Page">The page, from 1.</param>
internal sealed record UserQuery(string? Search, string? Filter, string? Role, int Page, int PageSize);

internal sealed record UserSummary(
    string Id,
    string? UserName,
    string? Email,
    bool EmailConfirmed,
    bool Locked,
    DateTimeOffset? LockoutEnd,
    bool TwoFactorEnabled,
    string[] Roles);

internal sealed record UserPage(UserSummary[] Items, int Total);

/// <param name="Fields">The application's own properties of its user type, e.g. <c>FirstName</c>.</param>
/// <param name="LastSeenAt">The last request or sign-in of the user, not of an administrator acting as them.</param>
internal sealed record UserDetails(
    UserSummary User,
    string? PhoneNumber,
    bool PhoneNumberConfirmed,
    bool LockoutEnabled,
    int AccessFailedCount,
    bool HasPassword,
    ExternalLogin[] Logins,
    UserClaim[] Claims,
    UserField[] Fields,
    DateTime? LastSeenAt);

internal sealed record ExternalLogin(string Provider, string? DisplayName);

internal sealed record UserClaim(string Type, string Value);

/// <param name="Label">What the application calls it, with <c>[Display]</c>.</param>
internal sealed record UserField(string Name, string? Value, string? Label);

/// <param name="Password">Without one the user signs in another way, e.g. with an external login or a link.</param>
internal sealed record NewUser(string UserName, string? Email, bool EmailConfirmed, string? Password);

internal sealed record UserChanges(string UserName, string? Email, bool EmailConfirmed, string? PhoneNumber);

internal sealed record RoleSummary(string Id, string Name, int Users);

/// <summary>A failure the panel shows to the administrator; the UI turns it into a problem response.</summary>
internal sealed class DirectoryException(DirectoryError error, string message) : Exception(message)
{
    public DirectoryError Error { get; } = error;

    /// <summary>Messages per field of the request, for <see cref="DirectoryError.Invalid"/>.</summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; init; }

    public static DirectoryException NotFound(string message) => new(DirectoryError.NotFound, message);

    public static DirectoryException Invalid(string field, string message) =>
        new(DirectoryError.Invalid, message) { Errors = new Dictionary<string, string[]> { [field] = [message] } };

    public static DirectoryException NoDatabase() => new(
        DirectoryError.NotSupported,
        "AuthWay has no database for groups and permissions: choose a storage package, e.g. UsePostgreSql.");
}

internal enum DirectoryError
{
    NotFound,
    Invalid,
    Conflict,
    NotSupported,
}
