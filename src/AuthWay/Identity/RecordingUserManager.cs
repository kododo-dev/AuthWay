using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Events;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay.Identity;

/// <summary>
/// The application's UserManager, when it has none of its own: records what happens to accounts, forgets cached access
/// when roles change, and ends the other sessions when the password changes.
/// </summary>
internal sealed class RecordingUserManager<TUser>(
    IUserStore<TUser> store,
    IOptions<IdentityOptions> options,
    IPasswordHasher<TUser> passwordHasher,
    IEnumerable<IUserValidator<TUser>> userValidators,
    IEnumerable<IPasswordValidator<TUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<TUser>> logger,
    ISecurityEvents events,
    IUserSessions sessions,
    IEnumerable<IAccountNotices> notices,
    IEnumerable<IConnectedApps> apps,
    AccessCache cache)
    : UserManager<TUser>(
        store, options, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
    where TUser : class
{
    public override Task<IdentityResult> CreateAsync(TUser user) =>
        Record(user, SecurityEventTypes.UserCreated, () => base.CreateAsync(user));

    public override async Task<IdentityResult> DeleteAsync(TUser user)
    {
        var result = await Record(user, SecurityEventTypes.UserDeleted, () => base.DeleteAsync(user));
        cache.Invalidate();
        if (result.Succeeded)
        {
            var id = await GetUserIdAsync(user);
            await sessions.RevokeAllAsync(id);
            foreach (var connected in apps)
                await connected.RemoveUserAsync(id);
        }
        return result;
    }

    public override Task<IdentityResult> ChangePasswordAsync(TUser user, string currentPassword, string newPassword) =>
        EndSessions(user, Record(user, SecurityEventTypes.PasswordChanged,
            () => base.ChangePasswordAsync(user, currentPassword, newPassword)));

    public override Task<IdentityResult> ResetPasswordAsync(TUser user, string token, string newPassword) =>
        EndSessions(user, Record(user, SecurityEventTypes.PasswordReset,
            () => base.ResetPasswordAsync(user, token, newPassword)));

    public override Task<IdentityResult> AddPasswordAsync(TUser user, string password) =>
        Record(user, SecurityEventTypes.PasswordAdded, () => base.AddPasswordAsync(user, password));

    public override Task<IdentityResult> RemovePasswordAsync(TUser user) =>
        Record(user, SecurityEventTypes.PasswordRemoved, () => base.RemovePasswordAsync(user));

    public override Task<IdentityResult> SetEmailAsync(TUser user, string? email) =>
        TellOldEmail(user, () => Record(user, SecurityEventTypes.EmailChanged, () => base.SetEmailAsync(user, email)));

    public override Task<IdentityResult> ChangeEmailAsync(TUser user, string newEmail, string token) =>
        TellOldEmail(user, () => Record(user, SecurityEventTypes.EmailChanged, () => base.ChangeEmailAsync(user, newEmail, token)));

    public override Task<IdentityResult> SetTwoFactorEnabledAsync(TUser user, bool enabled) =>
        Record(
            user,
            enabled ? SecurityEventTypes.TwoFactorEnabled : SecurityEventTypes.TwoFactorDisabled,
            () => base.SetTwoFactorEnabledAsync(user, enabled));

    public override Task<IdentityResult> AddLoginAsync(TUser user, UserLoginInfo login) =>
        Record(user, SecurityEventTypes.LoginAdded, () => base.AddLoginAsync(user, login), ("provider", login.LoginProvider));

    public override Task<IdentityResult> RemoveLoginAsync(TUser user, string loginProvider, string providerKey) =>
        Record(
            user, SecurityEventTypes.LoginRemoved,
            () => base.RemoveLoginAsync(user, loginProvider, providerKey), ("provider", loginProvider));

    public override Task<IdentityResult> AddToRoleAsync(TUser user, string role) =>
        ChangeRoles(user, "added", [role], () => base.AddToRoleAsync(user, role));

    public override Task<IdentityResult> AddToRolesAsync(TUser user, IEnumerable<string> roles)
    {
        var names = roles.ToArray();
        return ChangeRoles(user, "added", names, () => base.AddToRolesAsync(user, names));
    }

    public override Task<IdentityResult> RemoveFromRoleAsync(TUser user, string role) =>
        ChangeRoles(user, "removed", [role], () => base.RemoveFromRoleAsync(user, role));

    public override Task<IdentityResult> RemoveFromRolesAsync(TUser user, IEnumerable<string> roles)
    {
        var names = roles.ToArray();
        return ChangeRoles(user, "removed", names, () => base.RemoveFromRolesAsync(user, names));
    }

    public override async Task<IdentityResult> AccessFailedAsync(TUser user)
    {
        var locked = await IsLockedOutAsync(user);
        var result = await base.AccessFailedAsync(user);
        if (result.Succeeded && !locked && await IsLockedOutAsync(user))
            await RecordAsync(user, SecurityEventTypes.UserLockedOut);
        return result;
    }

    /// <summary>Whoever took over the account would change the address first, so the old one is told.</summary>
    private async Task<IdentityResult> TellOldEmail(TUser user, Func<Task<IdentityResult>> change)
    {
        var old = await GetEmailAsync(user) is { Length: > 0 } email && await IsEmailConfirmedAsync(user) ? email : null;
        var result = await change();
        if (result.Succeeded && old is not null
            && !string.Equals(old, await GetEmailAsync(user), StringComparison.OrdinalIgnoreCase))
            foreach (var notice in notices)
                notice.EmailChanged(await GetUserIdAsync(user), old);
        return result;
    }

    private async Task<IdentityResult> ChangeRoles(TUser user, string what, string[] roles, Func<Task<IdentityResult>> change)
    {
        var result = await Record(user, SecurityEventTypes.UserRolesChanged, change, (what, string.Join(", ", roles)));
        cache.Invalidate();
        return result;
    }

    /// <summary>The other sessions go: whoever has the old password may be in one of them.</summary>
    private async Task<IdentityResult> EndSessions(TUser user, Task<IdentityResult> change)
    {
        var result = await change;
        if (result.Succeeded)
            await sessions.RevokeAllAsync(await GetUserIdAsync(user), exceptCurrent: true);
        return result;
    }

    private async Task<IdentityResult> Record(
        TUser user, string type, Func<Task<IdentityResult>> change, params (string Name, string? Value)[] details)
    {
        var result = await change();
        if (result.Succeeded)
            await RecordAsync(user, type, details);
        return result;
    }

    private async Task RecordAsync(TUser user, string type, params (string Name, string? Value)[] details)
    {
        if (!PanelChange.IsRunning)
            await events.RecordAsync(new SecurityEvent(
                type, await GetUserIdAsync(user), await GetUserNameAsync(user), details.ToDictionary(d => d.Name, d => d.Value)));
    }
}

/// <summary>A change made through the panel, which is recorded there, as one event.</summary>
internal static class PanelChange
{
    private static readonly AsyncLocal<bool> Running = new();

    public static bool IsRunning => Running.Value;

    /// <summary>Until disposed, in the calling method and in what it calls.</summary>
    public static IDisposable Begin()
    {
        Running.Value = true;
        return new End();
    }

    private sealed class End : IDisposable
    {
        public void Dispose() => Running.Value = false;
    }
}
