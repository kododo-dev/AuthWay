using Microsoft.AspNetCore.Identity;

namespace Kododo.AuthWay;

/// <summary>Settings of AuthWay, on <see cref="AuthWayBuilder.Options"/>.</summary>
public sealed class AuthWayOptions
{
    // The path of a group is kept in a column of 1700 characters, 33 for each level.
    private const int GroupDepthLimit = 50;

    private int _maxGroupDepth = 10;
    private TimeSpan? _securityEventRetention = TimeSpan.FromDays(90);
    private TimeSpan _accessCacheDuration = TimeSpan.FromMinutes(1);
    private TimeSpan _reauthenticationTime = TimeSpan.FromMinutes(10);
    private string? _impersonationPermission;

    /// <summary>
    /// How long a user's roles and permissions are kept in memory. Changes made in the panel apply at once on the
    /// instance that made them; other instances follow after this time, and so do changes of roles by an application
    /// with a <c>UserManager</c> of its own. Default: one minute; zero turns the cache off.
    /// </summary>
    public TimeSpan AccessCacheDuration
    {
        get => _accessCacheDuration;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            _accessCacheDuration = value;
        }
    }

    /// <summary>How many levels the group tree may have, from 1 to 50. Default: 10.</summary>
    public int MaxGroupDepth
    {
        get => _maxGroupDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, GroupDepthLimit);
            _maxGroupDepth = value;
        }
    }

    /// <summary>
    /// The <c>AuthenticationType</c> of the identities whose user id is the id of an Identity user. Others get no
    /// permissions and no roles from groups, because their id may belong to someone else, e.g. at Google. Default: the
    /// identities ASP.NET Core Identity creates. For JWT bearer tokens the application issues to its Identity users,
    /// add <c>AuthenticationTypes.Federation</c>.
    /// </summary>
    public ISet<string> AuthenticationTypes { get; } =
        new HashSet<string>(StringComparer.Ordinal) { IdentityConstants.ApplicationScheme };

    /// <summary>
    /// How long security events are kept. Default: 90 days; <c>null</c> keeps them for good.
    /// </summary>
    public TimeSpan? SecurityEventRetention
    {
        get => _securityEventRetention;
        set
        {
            if (value is { } retention)
                ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
            _securityEventRetention = value;
        }
    }

    /// <summary>
    /// Keeps security events in the database, for the panel. Default: <c>true</c>; otherwise they are only logged and
    /// counted.
    /// </summary>
    public bool RecordSecurityEvents { get; set; } = true;

    /// <summary>
    /// Keeps the IP address and the browser with sessions and security events, which are personal data. Default:
    /// <c>true</c>. Behind a proxy the application needs <c>UseForwardedHeaders</c> to see the real address.
    /// </summary>
    public bool RecordClientDetails { get; set; } = true;

    /// <summary>
    /// The panel asks for the password or a passkey before an important change, and not again for this long. Users
    /// with neither are not asked. On the account pages, a user without a password has to have signed in within this
    /// time to change the email, the password, two-factor authentication, passkeys or logins, or to delete the
    /// account. Default: 10 minutes. Zero turns off asking in the panel; on the account pages a user without a password
    /// then has to have signed in within 10 minutes, as nothing else stops whoever took the session.
    /// </summary>
    public TimeSpan ReauthenticationTime
    {
        get => _reauthenticationTime;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            _reauthenticationTime = value;
        }
    }

    /// <summary>
    /// The permission to act as another user for 30 minutes. Needs the account pages and Identity's cookie. Nobody can
    /// act as a user with permissions or roles, also from groups, they do not have themselves, unless they have every
    /// permission. Default: none, so nobody may.
    /// </summary>
    public string? ImpersonationPermission
    {
        get => _impersonationPermission;
        set
        {
            if (value is not null)
                Authorization.PermissionNames.Validate(value);
            _impersonationPermission = value;
        }
    }

    internal bool PasskeysEnabled { get; set; } = true;

    /// <summary>The meter of AuthWay's metrics: the counter <c>authway.security_events</c>, with a <c>type</c>.</summary>
    public const string MeterName = "Kododo.AuthWay";

    internal bool SessionsEnabled { get; set; }

    internal HashSet<string> RolesWithAllPermissions { get; } = new(StringComparer.OrdinalIgnoreCase);
}
