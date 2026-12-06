using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Security.Claims;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Sessions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.Identity;

/// <summary>
/// <see cref="IUserDirectory"/> over the application's <see cref="UserManager{TUser}"/> and, when it registered roles,
/// <see cref="RoleManager{TRole}"/>. Scoped, like the managers.
/// </summary>
internal sealed class IdentityUserDirectory<TUser, TRole, TKey> : IUserDirectory
    where TUser : IdentityUser<TKey>
    where TRole : IdentityRole<TKey>
    where TKey : IEquatable<TKey>
{
    private const int MaxPageSize = 200;

    private readonly UserManager<TUser> _users;
    private readonly RoleManager<TRole>? _roles;
    private readonly AuthWayTypes _types;
    private readonly AuthWayDbContext<TKey>? _context;
    private readonly AccessCache _cache;
    private readonly AuthWayOptions _options;
    private readonly ISecurityEvents _events;
    private readonly IUserSessions _sessions;
    private readonly IServiceProvider _services;

    public IdentityUserDirectory(IServiceProvider services, AuthWayTypes types)
    {
        _users = services.GetService<UserManager<TUser>>()
            ?? throw new InvalidOperationException(
                $"AuthWay needs ASP.NET Core Identity for {typeof(TUser).Name}: call AddIdentity or AddIdentityCore " +
                "in the application, or AddAuthWay without types to let AuthWay keep the users.");
        _roles = services.GetService<RoleManager<TRole>>();
        _types = types;
        _context = services.GetService<AuthWayDbContext<TKey>>();
        _cache = services.GetRequiredService<AccessCache>();
        _options = services.GetRequiredService<AuthWayOptions>();
        _events = services.GetRequiredService<ISecurityEvents>();
        _sessions = services.GetRequiredService<IUserSessions>();
        _services = services;
    }

    public DirectoryCapabilities Capabilities => new(
        UserType: typeof(TUser).Name,
        KeyType: typeof(TKey).Name,
        Managed: _types.Managed,
        ListUsers: _users.SupportsQueryableUsers,
        Roles: _roles is not null && _users.SupportsUserRole,
        Lockout: _users.SupportsUserLockout,
        Email: _users.SupportsUserEmail,
        Phone: _users.SupportsUserPhoneNumber,
        TwoFactor: _users.SupportsUserTwoFactor,
        Logins: _users.SupportsUserLogin,
        Claims: _users.SupportsUserClaim,
        Passwords: _users.SupportsUserPassword,
        Groups: _context is not null,
        Permissions: _context is not null && _roles is not null && _users.SupportsUserRole,
        MaxGroupDepth: _options.MaxGroupDepth,
        Sessions: _options.SessionsEnabled,
        SecurityStamp: _users.SupportsUserSecurityStamp,
        Events: _context is not null && _options.RecordSecurityEvents,
        AccountPages: Links is not null,
        SendEmails: Links?.CanSend == true);

    // Not in the constructor: the account pages use this directory.
    private IAccountLinks? Links => _services.GetService<IAccountLinks>();

    public string? GetUserId(ClaimsPrincipal principal) => _users.GetUserId(principal);

    public async Task<UserPage> FindUsersAsync(UserQuery query, CancellationToken cancellationToken)
    {
        if (!_users.SupportsQueryableUsers)
            throw new DirectoryException(DirectoryError.NotSupported, "The user store cannot list users.");

        var users = _users.Users;

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // The normalized columns are indexed and make the search case-insensitive on every database.
            var name = _users.NormalizeName(query.Search.Trim());
            var email = _users.NormalizeEmail(query.Search.Trim());
            users = users.Where(u =>
                (u.NormalizedUserName != null && u.NormalizedUserName.Contains(name))
                || (u.NormalizedEmail != null && u.NormalizedEmail.Contains(email)));
        }

        var now = DateTimeOffset.UtcNow;
        users = query.Filter switch
        {
            UserFilters.Locked => users.Where(u => u.LockoutEnd != null && u.LockoutEnd > now),
            UserFilters.Unconfirmed => users.Where(u => !u.EmailConfirmed),
            UserFilters.Attention => users.Where(u =>
                (u.LockoutEnd != null && u.LockoutEnd > now) || (u.Email != null && u.Email != "" && !u.EmailConfirmed)),
            _ => users,
        };

        if (!string.IsNullOrWhiteSpace(query.Role) && Capabilities.Roles)
        {
            var ids = (await _users.GetUsersInRoleAsync(query.Role)).Select(u => u.Id).ToList();
            users = users.Where(u => ids.Contains(u.Id));
        }

        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var page = Math.Max(query.Page, 1);
        var total = await CountAsync(users, cancellationToken);
        var items = await ToListAsync(
            users.OrderBy(u => u.NormalizedUserName).Skip((page - 1) * pageSize).Take(pageSize),
            cancellationToken);

        var summaries = new List<UserSummary>(items.Count);
        foreach (var user in items)
            summaries.Add(await SummarizeAsync(user));
        return new UserPage(summaries.ToArray(), total);
    }

    public async Task<UserDetails?> GetUserAsync(string id, CancellationToken cancellationToken)
    {
        if (await _users.FindByIdAsync(id) is not { } user)
            return null;

        var logins = Capabilities.Logins
            ? (await _users.GetLoginsAsync(user)).Select(l => new ExternalLogin(l.LoginProvider, l.ProviderDisplayName)).ToArray()
            : [];
        var claims = Capabilities.Claims
            ? (await _users.GetClaimsAsync(user)).Select(c => new UserClaim(c.Type, c.Value)).ToArray()
            : [];

        return new UserDetails(
            await SummarizeAsync(user),
            user.PhoneNumber,
            user.PhoneNumberConfirmed,
            user.LockoutEnabled,
            user.AccessFailedCount,
            Capabilities.Passwords && await _users.HasPasswordAsync(user),
            logins,
            claims,
            OwnFields(user),
            await LastSeenAsync(user.Id, cancellationToken));
    }

    public async Task<string> CreateUserAsync(NewUser newUser, CancellationToken cancellationToken)
    {
        using var change = PanelChange.Begin();
        var user = Activator.CreateInstance<TUser>();
        user.UserName = newUser.UserName.Trim();
        user.Email = string.IsNullOrWhiteSpace(newUser.Email) ? null : newUser.Email.Trim();
        user.EmailConfirmed = user.Email is not null && newUser.EmailConfirmed;

        var result = string.IsNullOrEmpty(newUser.Password)
            ? await _users.CreateAsync(user)
            : await _users.CreateAsync(user, newUser.Password);
        ThrowOnFailure(result, "The user could not be created.");
        await RecordAsync(SecurityEventTypes.UserCreated, user);
        return await _users.GetUserIdAsync(user);
    }

    public async Task UpdateUserAsync(string id, UserChanges changes, CancellationToken cancellationToken)
    {
        using var change = PanelChange.Begin();
        var user = await FindUserAsync(id);
        var before = Profile(user);

        var userName = changes.UserName.Trim();
        if (!string.Equals(user.UserName, userName, StringComparison.Ordinal))
            ThrowOnFailure(await _users.SetUserNameAsync(user, userName), "The user name could not be changed.");

        var email = string.IsNullOrWhiteSpace(changes.Email) ? null : changes.Email.Trim();
        if (Capabilities.Email && !string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase))
            ThrowOnFailure(await _users.SetEmailAsync(user, email), "The email could not be changed.");

        var phone = string.IsNullOrWhiteSpace(changes.PhoneNumber) ? null : changes.PhoneNumber.Trim();
        if (Capabilities.Phone && !string.Equals(user.PhoneNumber, phone, StringComparison.Ordinal))
            ThrowOnFailure(await _users.SetPhoneNumberAsync(user, phone), "The phone number could not be changed.");

        // Changing the email resets the confirmation; the administrator decides about it here.
        user.EmailConfirmed = email is not null && changes.EmailConfirmed;
        ThrowOnFailure(await _users.UpdateAsync(user), "The user could not be saved.");

        var after = Profile(user);
        var changed = after.Keys.Where(k => after[k] != before[k]).ToArray();
        if (changed.Length > 0)
            await RecordAsync(SecurityEventTypes.UserUpdated, user, ("changed", string.Join(", ", changed)));
    }

    public async Task LockAsync(string id, DateTimeOffset? until, CancellationToken cancellationToken)
    {
        RequireLockout();
        if (until is { } end && end <= DateTimeOffset.UtcNow)
            throw DirectoryException.Invalid("until", "The end of the lockout must be in the future.");

        var user = await FindUserAsync(id);
        ThrowOnFailure(await _users.SetLockoutEnabledAsync(user, true), "The user could not be locked.");
        ThrowOnFailure(await _users.SetLockoutEndDateAsync(user, until ?? DateTimeOffset.MaxValue), "The user could not be locked.");
        await EndSessionsAsync(user, "The user could not be locked.");
        await RecordAsync(SecurityEventTypes.UserLocked, user, ("until", until?.UtcDateTime.ToString("u")));
    }

    public async Task UnlockAsync(string id, CancellationToken cancellationToken)
    {
        RequireLockout();
        var user = await FindUserAsync(id);
        ThrowOnFailure(await _users.SetLockoutEndDateAsync(user, null), "The user could not be unlocked.");
        ThrowOnFailure(await _users.ResetAccessFailedCountAsync(user), "The user could not be unlocked.");
        await RecordAsync(SecurityEventTypes.UserUnlocked, user);
    }

    public async Task DeleteUserAsync(string id, CancellationToken cancellationToken)
    {
        using var change = PanelChange.Begin();
        var user = await FindUserAsync(id);
        ThrowOnFailure(await _users.DeleteAsync(user), "The user could not be deleted.");
        if (_context is not null)
            await _context.GroupMembers.Where(m => m.UserId.Equals(user.Id)).ExecuteDeleteAsync(cancellationToken);
        _cache.Invalidate();
        await _sessions.RevokeAllAsync(Keys<TKey>.Format(user.Id), cancellationToken: CancellationToken.None);
        await RecordAsync(SecurityEventTypes.UserDeleted, user);
    }

    public async Task SetRolesAsync(string id, string[] roles, CancellationToken cancellationToken)
    {
        using var change = PanelChange.Begin();
        var roleManager = RequireRoles();
        var user = await FindUserAsync(id);

        var wanted = roles.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var role in wanted)
            if (!await roleManager.RoleExistsAsync(role))
                throw DirectoryException.Invalid("roles", $"The role {role} does not exist.");

        var current = await _users.GetRolesAsync(user);
        var toAdd = wanted.Where(r => !current.Contains(r, StringComparer.OrdinalIgnoreCase)).ToArray();
        var toRemove = current.Where(r => !wanted.Contains(r, StringComparer.OrdinalIgnoreCase)).ToArray();

        try
        {
            if (toRemove.Length > 0)
                ThrowOnFailure(await _users.RemoveFromRolesAsync(user, toRemove), "The roles could not be changed.");
            if (toAdd.Length > 0)
                ThrowOnFailure(await _users.AddToRolesAsync(user, toAdd), "The roles could not be changed.");
        }
        finally
        {
            _cache.Invalidate();
        }
        if (toAdd.Length > 0 || toRemove.Length > 0)
            await RecordAsync(
                SecurityEventTypes.UserRolesChanged, user,
                ("added", string.Join(", ", toAdd)), ("removed", string.Join(", ", toRemove)));
    }

    public async Task<RoleSummary[]> GetRolesAsync(CancellationToken cancellationToken)
    {
        var roleManager = RequireRoles();
        if (!roleManager.SupportsQueryableRoles)
            throw new DirectoryException(DirectoryError.NotSupported, "The role store cannot list roles.");

        var roles = await ToListAsync(roleManager.Roles.OrderBy(r => r.NormalizedName), cancellationToken);
        var summaries = new List<RoleSummary>(roles.Count);
        foreach (var role in roles)
        {
            var name = role.Name ?? "";
            var users = name.Length == 0 ? 0 : (await _users.GetUsersInRoleAsync(name)).Count;
            summaries.Add(new RoleSummary(await roleManager.GetRoleIdAsync(role), name, users));
        }
        return summaries.ToArray();
    }

    public async Task<string> CreateRoleAsync(string name, CancellationToken cancellationToken)
    {
        var roleManager = RequireRoles();
        var role = Activator.CreateInstance<TRole>();
        role.Name = name.Trim();
        ThrowOnFailure(await roleManager.CreateAsync(role), "The role could not be created.", field: "name");
        await RecordAsync(SecurityEventTypes.RoleCreated, null, ("role", role.Name));
        return await roleManager.GetRoleIdAsync(role);
    }

    public async Task RenameRoleAsync(string id, string name, CancellationToken cancellationToken)
    {
        var roleManager = RequireRoles();
        var role = await roleManager.FindByIdAsync(id) ?? throw DirectoryException.NotFound($"The role {id} does not exist.");
        var oldName = role.Name;
        ThrowOnFailure(await roleManager.SetRoleNameAsync(role, name.Trim()), "The role could not be renamed.", field: "name");
        ThrowOnFailure(await roleManager.UpdateAsync(role), "The role could not be renamed.", field: "name");
        foreach (var holder in _services.GetServices<IRoleHolders>())
            await holder.RenameAsync(oldName ?? "", role.Name ?? "", cancellationToken);
        // Cookies keep the old name for a while; without a new security stamp, which would sign everybody out.
        if (!string.Equals(oldName, role.Name, StringComparison.OrdinalIgnoreCase))
            _cache.Retire(oldName ?? "");
        _cache.Invalidate();
        await RecordAsync(SecurityEventTypes.RoleRenamed, null, ("role", role.Name), ("before", oldName));
    }

    public async Task DeleteRoleAsync(string id, CancellationToken cancellationToken)
    {
        var roleManager = RequireRoles();
        var role = await roleManager.FindByIdAsync(id) ?? throw DirectoryException.NotFound($"The role {id} does not exist.");
        ThrowOnFailure(await roleManager.DeleteAsync(role), "The role could not be deleted.");
        if (_context is not null)
        {
            await _context.RolePermissions.Where(p => p.RoleId.Equals(role.Id)).ExecuteDeleteAsync(cancellationToken);
            await _context.GroupRoles.Where(r => r.RoleId.Equals(role.Id)).ExecuteDeleteAsync(cancellationToken);
        }
        foreach (var holder in _services.GetServices<IRoleHolders>())
            await holder.RemoveAsync(role.Name ?? "", cancellationToken);
        _cache.Retire(role.Name ?? "");
        _cache.Invalidate();
        await RecordAsync(SecurityEventTypes.RoleDeleted, null, ("role", role.Name));
    }

    public async Task ResetTwoFactorAsync(string id, CancellationToken cancellationToken)
    {
        using var change = PanelChange.Begin();
        var user = await FindUserAsync(id);
        if (!_users.SupportsUserTwoFactor)
            throw new DirectoryException(DirectoryError.NotSupported, "The user store has no two-factor authentication.");
        ThrowOnFailure(await _users.SetTwoFactorEnabledAsync(user, false), "Two-factor authentication could not be turned off.");
        if (_users.SupportsUserAuthenticatorKey)
            ThrowOnFailure(await _users.ResetAuthenticatorKeyAsync(user), "The authenticator key could not be reset.");
        await RecordAsync(SecurityEventTypes.TwoFactorReset, user);
    }

    public async Task RevokeSessionAsync(string id, Guid sessionId, CancellationToken cancellationToken)
    {
        var user = await FindUserAsync(id);
        if (!await _sessions.RevokeAsync(id, sessionId, cancellationToken))
            throw DirectoryException.NotFound("The session does not exist.");
        await RecordAsync(SecurityEventTypes.SessionRevoked, user);
    }

    public async Task SignOutEverywhereAsync(string id, CancellationToken cancellationToken)
    {
        var user = await FindUserAsync(id);
        await EndSessionsAsync(user, "The user could not be signed out.");
        await RecordAsync(SecurityEventTypes.SessionsRevoked, user);
    }

    /// <summary>
    /// Ends the sessions AuthWay keeps at once, and the cookies it does not keep when they are next checked against
    /// the security stamp.
    /// </summary>
    private async Task EndSessionsAsync(TUser user, string failure)
    {
        if (_users.SupportsUserSecurityStamp)
            ThrowOnFailure(await _users.UpdateSecurityStampAsync(user), failure);
        await _sessions.RevokeAllAsync(Keys<TKey>.Format(user.Id), cancellationToken: CancellationToken.None);
    }

    private Task RecordAsync(string type, TUser? user, params (string Name, string? Value)[] details) =>
        _events.RecordAsync(new SecurityEvent(
            type,
            user is null ? null : Keys<TKey>.Format(user.Id),
            user?.UserName,
            details.Where(d => !string.IsNullOrEmpty(d.Value)).ToDictionary(d => d.Name, d => d.Value)));

    private static Dictionary<string, string?> Profile(TUser user) => new()
    {
        ["user name"] = user.UserName,
        ["email"] = user.Email,
        ["email confirmed"] = user.EmailConfirmed.ToString(),
        ["phone number"] = user.PhoneNumber,
    };

    private async Task<DateTime?> LastSeenAsync(TKey id, CancellationToken cancellationToken)
    {
        if (_context is null)
            return null;
        DateTime? last = null;
        if (_options.RecordSecurityEvents)
        {
            var userId = Keys<TKey>.Format(id);
            last = await _context.SecurityEvents.AsNoTracking()
                .Where(e => e.UserId == userId && e.Type == SecurityEventTypes.SignedIn)
                .OrderByDescending(e => e.Time).Select(e => (DateTime?)e.Time).FirstOrDefaultAsync(cancellationToken);
        }
        if (_options.SessionsEnabled)
        {
            var sessions = await _context.Sessions.AsNoTracking().Where(s => s.UserId.Equals(id))
                .OrderByDescending(s => s.LastSeenAt).Select(s => new { s.LastSeenAt, s.Ticket }).ToListAsync(cancellationToken);
            var protector = SessionTickets.Protector(_services.GetRequiredService<IDataProtectionProvider>());
            if (sessions.FirstOrDefault(s => !SessionTickets.IsImpersonation(protector, s.Ticket)) is { } own
                && (last is null || own.LastSeenAt > last))
                last = own.LastSeenAt;
        }
        return last;
    }

    private async Task<UserSummary> SummarizeAsync(TUser user)
    {
        var roles = Capabilities.Roles ? (await _users.GetRolesAsync(user)).Order(StringComparer.OrdinalIgnoreCase).ToArray() : [];
        return new UserSummary(
            await _users.GetUserIdAsync(user),
            user.UserName,
            user.Email,
            user.EmailConfirmed,
            user.LockoutEnd is { } end && end > DateTimeOffset.UtcNow,
            user.LockoutEnd,
            user.TwoFactorEnabled,
            roles);
    }

    private async Task<TUser> FindUserAsync(string id) =>
        await _users.FindByIdAsync(id) ?? throw DirectoryException.NotFound($"The user {id} does not exist.");

    private RoleManager<TRole> RequireRoles() =>
        Capabilities.Roles
            ? _roles!
            : throw new DirectoryException(
                DirectoryError.NotSupported,
                "The application has no roles: add them to Identity with AddRoles<TRole>().");

    private void RequireLockout()
    {
        if (!Capabilities.Lockout)
            throw new DirectoryException(DirectoryError.NotSupported, "The user store does not support lockout.");
    }

    /// <summary>The public properties the application added to its user type, shown read-only in the panel.</summary>
    private static UserField[] OwnFields(TUser user) =>
        OwnProperties.Select(p => new UserField(
            p.Name, Format(p.GetValue(user)), p.GetCustomAttribute<DisplayAttribute>()?.GetName())).ToArray();

    private static readonly PropertyInfo[] OwnProperties = typeof(TUser)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        // Declared by the application's type, not by IdentityUser<TKey> or its base types.
        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0
            && !p.DeclaringType!.IsAssignableFrom(typeof(IdentityUser<TKey>)))
        .Where(p => IsSimple(p.PropertyType))
        .OrderBy(p => p.MetadataToken)
        .ToArray();

    private static bool IsSimple(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
            || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly)
            || type == typeof(TimeOnly) || type == typeof(Guid) || type == typeof(TimeSpan);
    }

    private static string? Format(object? value) => value switch
    {
        null => null,
        IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static void ThrowOnFailure(IdentityResult result, string message, string? field = null)
    {
        if (result.Succeeded)
            return;

        var errors = result.Errors
            .GroupBy(e => field ?? FieldOf(e.Code))
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
        var conflict = result.Errors.Any(e => e.Code is "ConcurrencyFailure");
        throw new DirectoryException(conflict ? DirectoryError.Conflict : DirectoryError.Invalid, message) { Errors = errors };
    }

    /// <summary>The field of the request an Identity error is about, by its code.</summary>
    private static string FieldOf(string code) => code switch
    {
        _ when code.StartsWith("Password", StringComparison.Ordinal) => "password",
        _ when code.Contains("UserName", StringComparison.Ordinal) => "userName",
        _ when code.Contains("Email", StringComparison.Ordinal) => "email",
        _ when code.Contains("RoleName", StringComparison.Ordinal) => "name",
        _ when code.Contains("Role", StringComparison.Ordinal) => "roles",
        _ => "",
    };

    private static async Task<int> CountAsync<T>(IQueryable<T> query, CancellationToken cancellationToken) =>
        query is IAsyncEnumerable<T> ? await query.CountAsync(cancellationToken) : query.Count();

    private static async Task<List<T>> ToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken) =>
        query is IAsyncEnumerable<T> ? await query.ToListAsync(cancellationToken) : query.ToList();
}
