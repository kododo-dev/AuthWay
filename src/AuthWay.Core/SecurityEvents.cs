namespace Kododo.AuthWay;

/// <summary>
/// The security event log. AuthWay records its own events; the application can add others. The time, the address and
/// the signed-in user are added to each event.
/// </summary>
public interface ISecurityEvents
{
    /// <summary>Records an event. Never throws: a failure to record is logged, and must not stop the user.</summary>
    Task RecordAsync(SecurityEvent securityEvent, CancellationToken cancellationToken = default);
}

/// <summary>Something that happened to the security of the application.</summary>
/// <param name="Type">One of <see cref="SecurityEventTypes"/>, or the application's own, up to 64 characters.</param>
/// <param name="UserId">The user it happened to, if any.</param>
/// <param name="UserName">The name of that user at the time.</param>
/// <param name="Details">What else is worth knowing; no passwords or tokens.</param>
public sealed record SecurityEvent(
    string Type,
    string? UserId = null,
    string? UserName = null,
    IReadOnlyDictionary<string, string?>? Details = null);

/// <summary>The types of the events AuthWay records.</summary>
public static class SecurityEventTypes
{
#pragma warning disable CS1591 // The names say it.
    public const string SignedIn = "signin.succeeded";
    public const string SignInFailed = "signin.failed";
    public const string SignedOut = "signin.signed_out";
    public const string SessionRevoked = "session.revoked";
    public const string SessionsRevoked = "session.all_revoked";
    public const string UserCreated = "user.created";
    public const string UserUpdated = "user.updated";
    public const string UserDeleted = "user.deleted";
    public const string UserLocked = "user.locked";
    public const string UserLockedOut = "user.locked_out";
    public const string UserUnlocked = "user.unlocked";
    public const string UserRolesChanged = "user.roles_changed";
    public const string PasswordChanged = "account.password_changed";
    public const string PasswordReset = "account.password_reset";
    public const string PasswordAdded = "account.password_added";
    public const string PasswordRemoved = "account.password_removed";
    public const string EmailChanged = "account.email_changed";
    public const string TwoFactorEnabled = "account.two_factor_enabled";
    public const string TwoFactorDisabled = "account.two_factor_disabled";
    public const string LoginAdded = "account.login_added";
    public const string LoginRemoved = "account.login_removed";
    public const string PasswordLinkCreated = "account.password_link_created";
    public const string PasswordLinkSent = "account.password_link_sent";
    public const string TwoFactorReset = "account.two_factor_reset";
    public const string PasskeyAdded = "account.passkey_added";
    public const string PasskeyRemoved = "account.passkey_removed";
    public const string Reported = "account.reported";
    public const string AppAllowed = "app.allowed";
    public const string AppRevoked = "app.revoked";
    public const string AppCreated = "app.created";
    public const string AppChanged = "app.changed";
    public const string AppEnabled = "app.enabled";
    public const string AppDisabled = "app.disabled";
    public const string AppDeleted = "app.deleted";
    public const string AppSecretCreated = "app.secret_created";
    public const string AppSecretDeleted = "app.secret_deleted";
    public const string AppUsersRevoked = "app.users_revoked";
    public const string AppRolesChanged = "app.roles_changed";
    public const string AppLogoutFailed = "app.logout_failed";
    public const string ApiSaved = "app.api_saved";
    public const string ApiDeleted = "app.api_deleted";
    public const string KeyCreated = "app.key_created";
    public const string ImpersonationStarted = "impersonation.started";
    public const string ImpersonationAction = "impersonation.action";
    public const string ImpersonationEnded = "impersonation.ended";
    public const string SettingsChanged = "settings.changed";
    public const string RoleCreated = "role.created";
    public const string RoleRenamed = "role.renamed";
    public const string RoleDeleted = "role.deleted";
    public const string PermissionGranted = "role.permission_granted";
    public const string PermissionRevoked = "role.permission_revoked";
    public const string GroupCreated = "group.created";
    public const string GroupUpdated = "group.updated";
    public const string GroupMoved = "group.moved";
    public const string GroupDeleted = "group.deleted";
    public const string GroupMemberAdded = "group.member_added";
    public const string GroupMemberRemoved = "group.member_removed";
    public const string GroupAdminAdded = "group.admin_added";
    public const string GroupAdminRemoved = "group.admin_removed";
    public const string GroupRolesChanged = "group.roles_changed";
#pragma warning restore CS1591
}
