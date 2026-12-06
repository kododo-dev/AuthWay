using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QRCoder;

namespace Kododo.AuthWay.Account;

internal sealed class AccountService<TUser, TKey>(
    UserManager<TUser> users,
    IServiceProvider services,
    IServiceScopeFactory scopes,
    IHttpContextAccessor http,
    IAccessReader access,
    IUserDirectory directory,
    IUserSessions sessions,
    ISecurityEvents events,
    AuthWayOptions authWay,
    AccountOptions options,
    AccountTexts texts,
    IDataProtectionProvider protection,
    IHostEnvironment environment,
    AccountMailer mailer,
    KnownDevices devices,
    NoticeLinks notices,
    AccountLimits limits,
    IOptions<DataProtectionTokenProviderOptions> tokens,
    ILogger<AccountService<TUser, TKey>> logger) : IAccountService, IAccountLinks
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    private static readonly TimeSpan SetupTime = TimeSpan.FromMinutes(15);

    /// <summary>The base of links in background work, where there is no request.</summary>
    private string? _root;

    // Not in the constructor: the panel uses the links also when the application has no sign-in manager.
    private SignInManager<TUser> SignIn => services.GetService<SignInManager<TUser>>()
        ?? throw new InvalidOperationException("The account pages need Identity's sign-in manager: call AddSignInManager.");

    /// <summary>The application's own. Identity's only passes plain texts to the other sender, where AuthWay has better ones.</summary>
    private IEmailSender<TUser>? Sender =>
        services.GetService<IEmailSender<TUser>>() is { } sender
        && !sender.GetType().Name.StartsWith("DefaultMessageEmailSender", StringComparison.Ordinal)
            ? sender
            : null;

    private ITimeLimitedDataProtector SetupProtector =>
        protection.CreateProtector("Kododo.AuthWay.Account.Setup", "v1").ToTimeLimitedDataProtector();

    public async Task<Features> GetFeaturesAsync() => new(
        CanSend && users.SupportsUserEmail,
        CanRegister && users.SupportsUserPassword,
        ConfirmationRequired,
        Passkeys,
        users.SupportsUserAuthenticatorKey && users.SupportsUserTwoFactor,
        users.SupportsUserPhoneNumber,
        authWay.SessionsEnabled,
        options.AllowDeletion,
        services.GetService<IConnectedApps>() is not null,
        [.. (await SignIn.GetExternalAuthenticationSchemesAsync()).Where(s => !options.DisabledProviders.Contains(s.Name)).Select(s => new ExternalProvider(s.Name, s.DisplayName ?? s.Name))]);

    /// <summary>The EF Core store always says yes, also when the schema has no table for them.</summary>
    private bool Passkeys =>
        authWay.PasskeysEnabled && users.SupportsUserPasskey && users.Options.Stores.SchemaVersion >= IdentitySchemaVersions.Version3;

    private bool ConfirmationRequired =>
        users.Options.SignIn.RequireConfirmedEmail || users.Options.SignIn.RequireConfirmedAccount;

    /// <summary>
    /// Registration is open, and a new user can sign in: when the address has to be confirmed, only if the email with
    /// the link can be sent. Without a sender, or without an address for links, the pages leave it out, as they leave
    /// out the rest of what needs email.
    /// </summary>
    private bool CanRegister => options.AllowRegistration && (CanSend || !ConfirmationRequired);

    public async Task<SignInStep> SignInAsync(string name, string password, bool remember)
    {
        var user = await users.FindByNameAsync(name) ?? await FindByEmailAsync(name, onlyIfUnique: true);
        if (user is not null && await MustSetUpAsync(user))
        {
            var check = await SignIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
            return check.Succeeded ? await StartSetupAsync(user, remember, null) : SignInStep.Failed;
        }

        // Also when there is no such user, so that the attempt is recorded.
        var result = await SignIn.PasswordSignInAsync(user?.UserName ?? name, password, remember, lockoutOnFailure: true);
        return Step(result);
    }

    public async Task<bool> IsTwoFactorPendingAsync() => await SignIn.GetTwoFactorAuthenticationUserAsync() is not null;

    public async Task<bool> SignInTwoFactorAsync(string code, bool recovery, bool remember, bool rememberDevice)
    {
        var result = recovery
            ? await SignIn.TwoFactorRecoveryCodeSignInAsync(Clean(code))
            : await SignIn.TwoFactorAuthenticatorSignInAsync(Clean(code), remember, rememberDevice);
        return result.Succeeded;
    }

    public Task<string> GetPasskeyRequestAsync() => SignIn.MakePasskeyRequestOptionsAsync(null!);

    public async Task<bool> SignInWithPasskeyAsync(string credential)
    {
        if (!Passkeys)
            return false;
        try
        {
            return (await SignIn.PasskeySignInAsync(credential)).Succeeded;
        }
        catch (InvalidOperationException e)
        {
            // Sent without asking for the options first.
            logger.LogDebug(e, "A passkey was sent without a request for it.");
            return false;
        }
    }

    public Task SignOutAsync() => SignIn.SignOutAsync();

    public AuthenticationProperties ChallengeExternal(string provider, string callback, ClaimsPrincipal? linkTo) =>
        SignIn.ConfigureExternalAuthenticationProperties(provider, callback, linkTo is null ? null : users.GetUserId(linkTo));

    public async Task<ExternalStep> SignInExternalAsync()
    {
        if (await SignIn.GetExternalLoginInfoAsync() is not { } info || options.DisabledProviders.Contains(info.LoginProvider))
            return new ExternalStep(SignInStep.Failed);
        if (await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey) is not { } user)
            return new ExternalStep(SignInStep.Failed, info.Principal.FindFirstValue(ClaimTypes.Email), IsNew: true);
        if (await MustSetUpAsync(user))
            return new ExternalStep(
                await CanSignInAsync(user) ? await StartSetupAsync(user, false, info.LoginProvider) : SignInStep.Failed);
        return new ExternalStep(Step(
            await SignIn.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, false, bypassTwoFactor: false)));
    }

    public async Task<(string[] Errors, bool Confirm)> RegisterExternalAsync(string email)
    {
        if (!CanRegister || await SignIn.GetExternalLoginInfoAsync() is not { } info
            || options.DisabledProviders.Contains(info.LoginProvider))
            return ([texts["Sign-in failed."]], false);
        var user = NewUser(email);
        var result = await users.CreateAsync(user);
        if (!result.Succeeded)
            return (texts.Of(result, users.Options), false);
        result = await users.AddLoginAsync(user, info);
        if (!result.Succeeded)
        {
            await users.DeleteAsync(user);
            return (texts.Of(result, users.Options), false);
        }
        // The address is typed in, as for registration with a password.
        ConfirmNewAccount(user, email);
        if (!await SignIn.CanSignInAsync(user))
            return ([], true);
        await SignIn.SignInAsync(user, false, info.LoginProvider);
        return ([], false);
    }

    public async Task<(string[] Errors, bool Confirm)> RegisterAsync(string email, string password)
    {
        if (!CanRegister)
            return ([texts["Registration is closed."]], false);
        // Counted only below, for an account: a password the rules refuse is no email.
        if (CanSend && !limits.HasRoom(http.HttpContext))
            return ([texts["Too many tries. Try again later."]], false);
        var user = NewUser(email);
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
        {
            // The same answer as for a new account, so that it does not tell who has one; counted the same, too.
            if (ConfirmationRequired && result.Errors.All(e => e.Code is "DuplicateUserName" or "DuplicateEmail"))
            {
                if (CanSend)
                    limits.TryTake(http.HttpContext, email);
                return ([], true);
            }
            return (texts.Of(result, users.Options), false);
        }
        ConfirmNewAccount(user, email);
        if (!await SignIn.CanSignInAsync(user))
            return ([], true);
        await SignIn.SignInAsync(user, isPersistent: false);
        return ([], false);
    }

    /// <summary>
    /// Every new account gets an email, to an address anybody may type in: within the limits, and in the background,
    /// as for an address that has an account, since sending takes time. Over the limit the answer is the same, and
    /// the user can ask for the email again later.
    /// </summary>
    private void ConfirmNewAccount(TUser user, string email)
    {
        if (!CanSend || !limits.TryTake(http.HttpContext, email))
            return;
        var id = Id(user);
        InBackground(self => self.FindAsync(id), (self, found) => self.SendConfirmationAsync(found));
    }

    public void ForgotPassword(string email) => ToAddress(email, async (self, user) =>
    {
        if (user.EmailConfirmed)
            await self.SendPasswordLinkAsync(user);
    });

    public void ResendConfirmation(string email) => ToAddress(email, (self, user) => self.SendConfirmationAsync(user));

    /// <summary>Within the limits, which are the same whether the account exists or not.</summary>
    private void ToAddress(string email, Func<AccountService<TUser, TKey>, TUser, Task> action)
    {
        if (CanSend && limits.TryTake(http.HttpContext, email))
            InBackground(self => self.FindByEmailAsync(email, onlyIfUnique: false), action);
    }

    /// <summary>Not awaited: how long the answer takes must not tell whether the account exists.</summary>
    private void InBackground(
        Func<AccountService<TUser, TKey>, Task<TUser?>> find, Func<AccountService<TUser, TKey>, TUser, Task> action)
    {
        if (!CanSend)
            return;
        if (EmailRoot is not { } root)
            return;
        var started = limits.TryRun(async () =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var self = scope.ServiceProvider.GetRequiredService<AccountService<TUser, TKey>>();
                self._root = root;
                if (await find(self) is { } user)
                    await action(self, user);
            }
            catch (Exception e)
            {
                logger.LogError(e, "An email with an account link was not sent.");
            }
        });
        if (!started)
            logger.LogWarning("Too many emails with account links wait to be sent; this one is not sent.");
    }

    public async Task<string[]> ResetPasswordAsync(string userId, string token, string password)
    {
        if (await FindAsync(userId) is not { } user || Decode(token) is not { } decoded)
            return [texts["This link is no longer valid."]];
        var result = await users.ResetPasswordAsync(user, decoded, password);
        // Whoever has the email of the user is the user.
        if (result.Succeeded && options.SecurityEmails && http.HttpContext is { } context && users.SupportsUserSecurityStamp)
            devices.Remember(context, userId, await users.GetSecurityStampAsync(user));
        return texts.Of(result, users.Options);
    }

    public Notice? GetNotice(string? token) => notices.Open(token);

    public async Task<NotMeResult?> SecureAsync(string? token)
    {
        if (notices.Open(token) is not { } notice || await FindAsync(notice.UserId) is not { } user)
            return null;
        var details = new Dictionary<string, string?> { ["about"] = notice.Type };
        if (notice.Device is { } device)
            details["device"] = device;
        await events.RecordAsync(new SecurityEvent(SecurityEventTypes.Reported, notice.UserId, user.UserName, details));

        // A link would go to whoever changed the address. An administrator has to decide whose account it is.
        var sameEmail = string.Equals(user.Email, notice.Email, StringComparison.OrdinalIgnoreCase);
        if (!sameEmail && users.SupportsUserLockout)
        {
            await directory.LockAsync(notice.UserId, null, default);
            return NotMeResult.Locked;
        }
        await directory.SignOutEverywhereAsync(notice.UserId, default);
        if (!CanSend || !sameEmail || !user.EmailConfirmed)
            return NotMeResult.SignedOut;
        // The stamp is new, and links are made for it.
        await SendPasswordLinkAsync((await FindAsync(notice.UserId))!);
        return NotMeResult.LinkSent;
    }

    public async Task<bool> ConfirmEmailAsync(string userId, string token, string? newEmail)
    {
        if (await FindAsync(userId) is not { } user || Decode(token) is not { } decoded)
            return false;
        if (string.IsNullOrEmpty(newEmail))
            return (await users.ConfirmEmailAsync(user, decoded)).Succeeded;

        var nameIsEmail = string.Equals(user.UserName, user.Email, StringComparison.OrdinalIgnoreCase);
        if (!(await users.ChangeEmailAsync(user, newEmail, decoded)).Succeeded)
            return false;
        if (nameIsEmail && !(await users.SetUserNameAsync(user, newEmail)).Succeeded)
            logger.LogWarning("The user {User} keeps the old email address as the user name: the new one is taken.", userId);
        return true;
    }

    public async Task<AuthenticatorSetup?> GetRequiredSetupAsync(string token) =>
        await OpenSetupAsync(token) is { } setup ? await SetupOfAsync(setup.User) : null;

    public async Task<string[]?> FinishRequiredSetupAsync(string token, string code)
    {
        if (await OpenSetupAsync(token) is not { } setup || !await VerifyAsync(setup.User, code))
            return null;
        var codes = await EnableAsync(setup.User);
        await SignIn.SignInAsync(setup.User, setup.Remember, setup.Method);
        return codes;
    }

    private async Task<bool> MustSetUpAsync(TUser user) =>
        !user.TwoFactorEnabled && await IsTwoFactorRequiredAsync(user);

    private async Task<bool> IsTwoFactorRequiredAsync(TUser user) =>
        options.TwoFactorRoles.Count > 0
        && (await access.LoadAsync(Id(user), default)).Roles.Any(r => options.TwoFactorRoles.Contains(r.Role));

    /// <summary>The user has proved who they are, but is not signed in until they have an authenticator app.</summary>
    private async Task<SignInStep> StartSetupAsync(TUser user, bool remember, string? method)
    {
        // Before the stamp, which a new key changes.
        await KeyOfAsync(user);
        var stamp = await users.GetSecurityStampAsync(user);
        var token = SetupProtector.Protect(string.Join('\n', Id(user), stamp, remember, method), SetupTime);
        return new SignInStep(SignInStatus.SetUpTwoFactor, token);
    }

    private async Task<(TUser User, bool Remember, string? Method)?> OpenSetupAsync(string token)
    {
        try
        {
            var parts = SetupProtector.Unprotect(token).Split('\n');
            if (await FindAsync(parts[0]) is { } user
                && !user.TwoFactorEnabled
                && await users.GetSecurityStampAsync(user) == parts[1]
                && await CanSignInAsync(user))
                return (user, bool.Parse(parts[2]), parts[3].Length == 0 ? null : parts[3]);
        }
        catch (CryptographicException)
        {
        }
        return null;
    }

    private async Task<bool> CanSignInAsync(TUser user) =>
        await SignIn.CanSignInAsync(user) && !(users.SupportsUserLockout && await users.IsLockedOutAsync(user));

    public async Task<Profile?> GetProfileAsync(ClaimsPrincipal principal)
    {
        if (await users.GetUserAsync(principal) is not { } user)
            return null;
        return new Profile(
            Id(user), user.UserName, user.Email, user.EmailConfirmed, user.PhoneNumber,
            await users.HasPasswordAsync(user),
            user.TwoFactorEnabled,
            await IsTwoFactorRequiredAsync(user),
            users.SupportsUserTwoFactorRecoveryCodes ? await users.CountRecoveryCodesAsync(user) : 0,
            Passkeys
                ? [.. (await users.GetPasskeysAsync(user)).Select(p => new PasskeyInfo(Base64Url.EncodeToString(p.CredentialId), p.Name, p.CreatedAt))]
                : [],
            users.SupportsUserLogin
                ? [.. (await users.GetLoginsAsync(user)).Select(l => new LoginInfo(l.LoginProvider, l.ProviderKey, l.ProviderDisplayName ?? l.LoginProvider))]
                : [],
            await sessions.GetAsync(Id(user)));
    }

    public async Task<bool> CheckPasswordAsync(ClaimsPrincipal principal, string? password)
    {
        var user = await RequireAsync(principal);
        // Without a password, whoever took the session must not add a way in of their own.
        return await users.HasPasswordAsync(user)
            ? (await SignIn.CheckPasswordSignInAsync(user, password ?? "", lockoutOnFailure: true)).Succeeded
            : await IsSignInRecentAsync();
    }

    public async Task<bool> IsSignInRecentAsync()
    {
        if (http.HttpContext is not { } context)
            return false;
        var cookie = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        return cookie.Succeeded && cookie.Properties is { } properties
            && Events.SignInTime.Of(properties) is { } time
            && DateTimeOffset.UtcNow - time < PasswordlessTime;
    }

    /// <summary>
    /// For an account without a password: <see cref="AuthWayOptions.ReauthenticationTime"/>, and when that is zero
    /// <see cref="PasswordlessDefault"/>, as nothing else stops whoever took the session.
    /// </summary>
    private TimeSpan PasswordlessTime =>
        authWay.ReauthenticationTime > TimeSpan.Zero ? authWay.ReauthenticationTime : PasswordlessDefault;

    internal static readonly TimeSpan PasswordlessDefault = TimeSpan.FromMinutes(10);

    public async Task<string[]> SetPhoneAsync(ClaimsPrincipal principal, string? phone)
    {
        var user = await RequireAsync(principal);
        var result = await users.SetPhoneNumberAsync(user, string.IsNullOrWhiteSpace(phone) ? null : phone.Trim());
        if (result.Succeeded)
            await SignIn.RefreshSignInAsync(user);
        return texts.Of(result, users.Options);
    }

    public async Task<string[]> StartEmailChangeAsync(ClaimsPrincipal principal, string email)
    {
        var user = await RequireAsync(principal);
        if (!CanSend)
            return [texts["The application cannot send emails."]];
        // The new address is anybody's: whoever took the session must not flood it.
        if (!limits.TryTakeForUser(Id(user), email))
            return [texts["Too many tries. Try again later."]];
        var token = await users.GenerateChangeEmailTokenAsync(user, email);
        if (Link("confirm-email", Id(user), token, email) is not { } link)
            return [texts["The application cannot send emails."]];
        await SendConfirmationLinkAsync(user, email, link);
        return [];
    }

    public async Task<string[]> ChangePasswordAsync(ClaimsPrincipal principal, string? current, string password)
    {
        var user = await RequireAsync(principal);
        var result = await users.HasPasswordAsync(user)
            ? await users.ChangePasswordAsync(user, current ?? "", password)
            : await users.AddPasswordAsync(user, password);
        if (result.Succeeded)
            await SignIn.RefreshSignInAsync(user);
        return texts.Of(result, users.Options);
    }

    public async Task<AuthenticatorSetup> GetSetupAsync(ClaimsPrincipal principal)
    {
        var user = await RequireAsync(principal);
        var isNew = await users.GetAuthenticatorKeyAsync(user) is null;
        var setup = await SetupOfAsync(user);
        // A new key changes the security stamp.
        if (isNew)
            await SignIn.RefreshSignInAsync(user);
        return setup;
    }

    public async Task<string[]?> EnableTwoFactorAsync(ClaimsPrincipal principal, string code)
    {
        var user = await RequireAsync(principal);
        if (user.TwoFactorEnabled || !await VerifyAsync(user, code))
            return null;
        var codes = await EnableAsync(user);
        await SignIn.RefreshSignInAsync(user);
        return codes;
    }

    public async Task<bool> DisableTwoFactorAsync(ClaimsPrincipal principal)
    {
        var user = await RequireAsync(principal);
        if (await IsTwoFactorRequiredAsync(user))
            return false;
        var result = await users.SetTwoFactorEnabledAsync(user, false);
        // The next time with a new key: the old one may be why the user turns it off.
        await users.ResetAuthenticatorKeyAsync(user);
        await SignIn.RefreshSignInAsync(user);
        return result.Succeeded;
    }

    public async Task<string[]> NewRecoveryCodesAsync(ClaimsPrincipal principal)
    {
        var user = await RequireAsync(principal);
        return user.TwoFactorEnabled ? [.. await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10) ?? []] : [];
    }

    public async Task<string> GetPasskeyCreationAsync(ClaimsPrincipal principal)
    {
        var user = await RequireAsync(principal);
        var name = user.UserName ?? Id(user);
        return await SignIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity { Id = Id(user), Name = name, DisplayName = name });
    }

    public async Task<bool> AddPasskeyAsync(ClaimsPrincipal principal, string credential, string? name)
    {
        var user = await RequireAsync(principal);
        PasskeyAttestationResult attestation;
        try
        {
            attestation = await SignIn.PerformPasskeyAttestationAsync(credential);
        }
        catch (InvalidOperationException e)
        {
            logger.LogDebug(e, "A passkey was sent without a request for it.");
            return false;
        }
        if (!attestation.Succeeded)
        {
            logger.LogInformation(attestation.Failure, "The passkey of the user {User} was not accepted.", Id(user));
            return false;
        }
        if (attestation.UserEntity.Id != Id(user))
            return false;
        name = name?.Trim();
        attestation.Passkey.Name = string.IsNullOrEmpty(name) ? null : name[..Math.Min(name.Length, 100)];
        if (!(await users.AddOrUpdatePasskeyAsync(user, attestation.Passkey)).Succeeded)
            return false;
        await RecordAsync(SecurityEventTypes.PasskeyAdded, user);
        return true;
    }

    public async Task RemovePasskeyAsync(ClaimsPrincipal principal, string id)
    {
        var user = await RequireAsync(principal);
        if (Base64Url.IsValid(id) && (await users.RemovePasskeyAsync(user, Base64Url.DecodeFromChars(id))).Succeeded)
            await RecordAsync(SecurityEventTypes.PasskeyRemoved, user);
    }

    public async Task<bool> AddLoginAsync(ClaimsPrincipal principal)
    {
        var user = await RequireAsync(principal);
        // Only a login that this user asked for: the id is in the protected state.
        if (await SignIn.GetExternalLoginInfoAsync(Id(user)) is not { } info || options.DisabledProviders.Contains(info.LoginProvider))
            return false;
        var result = await users.AddLoginAsync(user, info);
        await http.HttpContext!.SignOutAsync(IdentityConstants.ExternalScheme);
        if (result.Succeeded)
            await SignIn.RefreshSignInAsync(user);
        return result.Succeeded;
    }

    public async Task<bool> RemoveLoginAsync(ClaimsPrincipal principal, string provider, string key)
    {
        var user = await RequireAsync(principal);
        // Not the last way to sign in.
        if (!await users.HasPasswordAsync(user)
            && !(await users.GetLoginsAsync(user)).Any(l =>
                !options.DisabledProviders.Contains(l.LoginProvider) && (l.LoginProvider != provider || l.ProviderKey != key))
            && (!Passkeys || (await users.GetPasskeysAsync(user)).Count == 0))
            return false;
        var result = await users.RemoveLoginAsync(user, provider, key);
        if (result.Succeeded)
            await SignIn.RefreshSignInAsync(user);
        return result.Succeeded;
    }

    public async Task RevokeSessionAsync(ClaimsPrincipal principal, Guid id)
    {
        var user = await RequireAsync(principal);
        if (await sessions.RevokeAsync(Id(user), id))
            await RecordAsync(SecurityEventTypes.SessionRevoked, user);
    }

    public async Task RevokeOtherSessionsAsync(ClaimsPrincipal principal)
    {
        var user = await RequireAsync(principal);
        await users.UpdateSecurityStampAsync(user);
        await sessions.RevokeAllAsync(Id(user), exceptCurrent: true);
        await SignIn.RefreshSignInAsync(user);
        await RecordAsync(SecurityEventTypes.SessionsRevoked, user);
    }

    public async Task<Dictionary<string, object?>> GetPersonalDataAsync(ClaimsPrincipal principal)
    {
        var user = await RequireAsync(principal);
        var data = typeof(TUser).GetProperties()
            .Where(p => Attribute.IsDefined(p, typeof(PersonalDataAttribute)))
            .ToDictionary(p => p.Name, p => p.GetValue(user));
        if (users.SupportsUserLogin)
            data["Logins"] = (await users.GetLoginsAsync(user)).Select(l => new { l.LoginProvider, l.ProviderKey }).ToArray();
        data["Sessions"] = (await sessions.GetAsync(Id(user)))
            .Select(s => new { s.CreatedAt, s.LastSeenAt, s.IpAddress, s.UserAgent }).ToArray();
        if (services.GetService<IConnectedApps>() is { } connected)
            data["Applications"] = (await connected.GetAsync(Id(user)))
                .Select(a => new { a.Name, Scopes = a.Scopes.Select(s => s.Name), a.AllowedAt, a.LastUsedAt }).ToArray();
        return data;
    }

    public async Task DeleteAsync(ClaimsPrincipal principal)
    {
        if (!options.AllowDeletion)
            throw new InvalidOperationException("Users may not delete their accounts here.");
        await directory.DeleteUserAsync(Id(await RequireAsync(principal)), default);
        await SignIn.SignOutAsync();
    }

    public bool CanSend =>
        (Sender is not null || mailer.CanSend)
        && LinkAddress.IsKnown(options, environment, services);

    public async Task<string> CreatePasswordLinkAsync(string userId)
    {
        var user = await FindAsync(userId) ?? throw DirectoryException.NotFound("The user does not exist.");
        // For the administrator who asked for it, so the host of the request is theirs.
        var link = (await PasswordLinkAsync(user, forEmail: false))!;
        await RecordAsync(SecurityEventTypes.PasswordLinkCreated, user);
        return link;
    }

    public async Task SendPasswordLinkAsync(string userId)
    {
        var user = await FindWithEmailAsync(userId);
        if (!await SendPasswordLinkAsync(user))
            throw NoLink();
        await RecordAsync(SecurityEventTypes.PasswordLinkSent, user);
    }

    async Task IAccountLinks.SendConfirmationAsync(string userId)
    {
        var user = await FindWithEmailAsync(userId);
        if (user.EmailConfirmed)
            throw new DirectoryException(DirectoryError.Conflict, "The email address is already confirmed.");
        if (!await SendConfirmationAsync(user))
            throw NoLink();
    }

    /// <summary>For the administrator, who would otherwise read that the email is sent.</summary>
    private static DirectoryException NoLink() => new(DirectoryError.NotSupported,
        "The email is not sent: the host of this request is not in AllowedHosts, so the link would have no safe address. " +
        "Set AccountOptions.PublicUrl or open the panel at an allowed host.");

    public bool CanNotify => mailer.CanSend && users.SupportsUserEmail;

    public async Task NotifyImpersonationAsync(string userId, string? actorName, DateTimeOffset endsAt)
    {
        if (!mailer.CanSend || await FindAsync(userId) is not { Email: { Length: > 0 } email })
            return;
        var ends = endsAt.UtcDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture);
        await mailer.SendAsync(email, new AccountMail(
            texts["An administrator entered your account in {0}", mailer.Title],
            texts["The administrator {0} sees {1} as you, until {2} (UTC) at the latest.", actorName ?? "", mailer.Title, ends],
            Note: texts["What they do is recorded. They cannot change your password or email."]));
    }

    private async Task<TUser> FindWithEmailAsync(string userId)
    {
        var user = await FindAsync(userId) ?? throw DirectoryException.NotFound("The user does not exist.");
        if (!CanSend)
            throw new DirectoryException(DirectoryError.NotSupported, "The application cannot send emails.");
        if (string.IsNullOrEmpty(user.Email))
            throw new DirectoryException(DirectoryError.Conflict, "The user has no email address.");
        return user;
    }

    /// <returns>Whether the email went out: not without an address for the link.</returns>
    private async Task<bool> SendPasswordLinkAsync(TUser user)
    {
        if (!CanSend || user.Email is not { Length: > 0 } email || await PasswordLinkAsync(user) is not { } link)
            return false;
        if (Sender is { } sender)
            await sender.SendPasswordResetLinkAsync(user, email, Html(link));
        else if (await users.HasPasswordAsync(user))
            await mailer.SendAsync(email, new AccountMail(
                texts["Set a new password"],
                texts["Someone asked for a new password to your account. If it was you, use the button."],
                Button: texts["Set a new password"],
                Link: link,
                Note: texts["The link works for {0} hours. If it was not you, do nothing and the password stays.", Hours]));
        else
            await mailer.SendAsync(email, new AccountMail(
                texts["Your account in {0}", mailer.Title],
                texts["You have a new account in {0}. Set a password to start.", mailer.Title],
                Button: texts["Set the password"],
                Link: link,
                Note: texts["The link works for {0} hours. If this is a mistake, do nothing.", Hours]));
        return true;
    }

    /// <returns>Whether the email went out: not without an address for the link.</returns>
    private async Task<bool> SendConfirmationAsync(TUser user)
    {
        if (!CanSend || user.Email is not { Length: > 0 } email || user.EmailConfirmed
            || Link("confirm-email", Id(user), await users.GenerateEmailConfirmationTokenAsync(user)) is not { } link)
            return false;
        await SendConfirmationLinkAsync(user, email, link);
        return true;
    }

    private Task SendConfirmationLinkAsync(TUser user, string email, string link) =>
        Sender is { } sender
            ? sender.SendConfirmationLinkAsync(user, email, Html(link))
            : mailer.SendAsync(email, new AccountMail(
                texts["Confirm your email"],
                texts["Use the button to confirm that this address is yours."],
                Button: texts["Confirm the email address"],
                Link: link,
                Note: texts["The link works for {0} hours.", Hours]));

    private int Hours => (int)Math.Ceiling(tokens.Value.TokenLifespan.TotalHours);

    private async Task<string?> PasswordLinkAsync(TUser user, bool forEmail = true) =>
        Link("reset-password", Id(user), await users.GeneratePasswordResetTokenAsync(user), forEmail: forEmail);

    /// <returns><c>null</c> for an email, when the host of the request is not one the application allows.</returns>
    private string? Link(string page, string userId, string token, string? email = null, bool forEmail = true)
    {
        var query = new Dictionary<string, string?>
        {
            ["id"] = userId,
            ["token"] = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)),
        };
        if (email is not null)
            query["email"] = email;
        if ((_root ?? (forEmail ? EmailRoot : RequestRoot)) is not { } root)
            return null;
        return QueryHelpers.AddQueryString($"{root}{options.Path}/{page}", query);
    }

    /// <summary>
    /// The base of links that go into emails. The host of the request is used only where it cannot be chosen by
    /// whoever sends it: otherwise anyone could ask for a password reset of someone else and have the email link with
    /// a valid token point to their own server. <c>null</c>, and a warning, when the host of this request is not one
    /// of <c>AllowedHosts</c> after all, e.g. from <c>X-Forwarded-Host</c>.
    /// </summary>
    private string? EmailRoot
    {
        get
        {
            if (options.PublicUrl is { } url)
                return url;
            if (!LinkAddress.IsKnown(options, environment, services))
                throw new InvalidOperationException(
                    "Links in emails need AccountOptions.PublicUrl, or AllowedHosts limited to the hosts of the application.");
            var root = RequestRoot;
            var request = http.HttpContext!.Request;
            if (LinkAddress.RequestHostIsAllowed(request, services))
                return root;
            logger.LogWarning(
                "An email with a link is not sent: the host {Host} of the request is not in AllowedHosts. Set AccountOptions.PublicUrl.",
                request.Host.Value);
            return null;
        }
    }

    private string RequestRoot
    {
        get
        {
            if (options.PublicUrl is { } url)
                return url;
            var request = http.HttpContext?.Request
                ?? throw new InvalidOperationException("Set AccountOptions.PublicUrl to create links outside a request.");
            return $"{request.Scheme}://{request.Host}{request.PathBase}";
        }
    }

    /// <summary>As Identity's own pages give links to the sender, which puts them into HTML.</summary>
    private static string Html(string link) => HtmlEncoder.Default.Encode(link);

    private static string? Decode(string token)
    {
        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static SignInStep Step(SignInResult result) =>
        result.Succeeded ? new SignInStep(SignInStatus.Done)
        : result.RequiresTwoFactor ? new SignInStep(SignInStatus.TwoFactor)
        : SignInStep.Failed;

    private static TUser NewUser(string email)
    {
        var user = Activator.CreateInstance<TUser>();
        user.UserName = email;
        user.Email = email;
        return user;
    }

    private static string Id(TUser user) => Keys<TKey>.Format(user.Id);

    private async Task<TUser?> FindAsync(string id) =>
        Keys<TKey>.TryParse(id, out _) ? await users.FindByIdAsync(id) : null;

    private async Task<TUser> RequireAsync(ClaimsPrincipal principal) =>
        await users.GetUserAsync(principal) ?? throw new InvalidOperationException("The signed-in user no longer exists.");

    /// <summary>Signing in with an address is possible only when each belongs to one user.</summary>
    private async Task<TUser?> FindByEmailAsync(string email, bool onlyIfUnique)
    {
        if (!users.SupportsUserEmail || (onlyIfUnique && !users.Options.User.RequireUniqueEmail))
            return null;
        try
        {
            return await users.FindByEmailAsync(email);
        }
        catch (InvalidOperationException)
        {
            logger.LogWarning("Several users share an email address, so it does not tell which of them is meant.");
            return null;
        }
    }

    private Task<bool> VerifyAsync(TUser user, string code) =>
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, Clean(code));

    private async Task<string[]> EnableAsync(TUser user)
    {
        await users.SetTwoFactorEnabledAsync(user, true);
        return [.. await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10) ?? []];
    }

    private async Task<string> KeyOfAsync(TUser user)
    {
        if (await users.GetAuthenticatorKeyAsync(user) is { Length: > 0 } key)
            return key;
        await users.ResetAuthenticatorKeyAsync(user);
        return (await users.GetAuthenticatorKeyAsync(user))!;
    }

    private async Task<AuthenticatorSetup> SetupOfAsync(TUser user)
    {
        var key = await KeyOfAsync(user);
        var issuer = Uri.EscapeDataString(options.Title ?? environment.ApplicationName);
        var name = Uri.EscapeDataString(user.Email ?? user.UserName ?? Id(user));
        using var data = QRCodeGenerator.GenerateQrCode(
            $"otpauth://totp/{issuer}:{name}?secret={key}&issuer={issuer}&digits=6", QRCodeGenerator.ECCLevel.M);
        using var svg = new SvgQRCode(data);
        return new AuthenticatorSetup(string.Join(' ', key.Chunk(4).Select(c => new string(c))), svg.GetGraphic(4));
    }

    private static string Clean(string code) => code.Replace(" ", "").Trim();

    private Task RecordAsync(string type, TUser user) =>
        events.RecordAsync(new SecurityEvent(type, Id(user), user.UserName));
}
