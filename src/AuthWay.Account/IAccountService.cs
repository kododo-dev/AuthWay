using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;

namespace Kododo.AuthWay.Account;

/// <summary>What the pages do, over the application's Identity. Not generic, so the pages are not.</summary>
internal interface IAccountService
{
    Task<Features> GetFeaturesAsync();

    Task<SignInStep> SignInAsync(string name, string password, bool remember);
    Task<bool> IsTwoFactorPendingAsync();
    Task<bool> SignInTwoFactorAsync(string code, bool recovery, bool remember, bool rememberDevice);
    Task<string> GetPasskeyRequestAsync();
    Task<bool> SignInWithPasskeyAsync(string credential);
    Task SignOutAsync();

    AuthenticationProperties ChallengeExternal(string provider, string callback, ClaimsPrincipal? linkTo = null);
    Task<ExternalStep> SignInExternalAsync();

    /// <returns>Errors, and whether the user still has to confirm the email address.</returns>
    Task<(string[] Errors, bool Confirm)> RegisterExternalAsync(string email);
    Task<(string[] Errors, bool Confirm)> RegisterAsync(string email, string password);
    void ForgotPassword(string email);
    void ResendConfirmation(string email);
    Task<string[]> ResetPasswordAsync(string userId, string token, string password);
    Notice? GetNotice(string? token);
    Task<NotMeResult?> SecureAsync(string? token);
    Task<bool> ConfirmEmailAsync(string userId, string token, string? newEmail);

    Task<AuthenticatorSetup?> GetRequiredSetupAsync(string token);

    /// <returns>Recovery codes, or <c>null</c> when the code is wrong.</returns>
    Task<string[]?> FinishRequiredSetupAsync(string token, string code);

    Task<Profile?> GetProfileAsync(ClaimsPrincipal principal);
    /// <summary>The password; without one, a recent sign-in, as <see cref="IsSignInRecentAsync"/> says.</summary>
    Task<bool> CheckPasswordAsync(ClaimsPrincipal principal, string? password);

    /// <summary>
    /// The user signed in, not only kept a session, within <see cref="AuthWayOptions.ReauthenticationTime"/>, or 10
    /// minutes when that is zero.
    /// </summary>
    Task<bool> IsSignInRecentAsync();
    Task<string[]> SetPhoneAsync(ClaimsPrincipal principal, string? phone);
    Task<string[]> StartEmailChangeAsync(ClaimsPrincipal principal, string email);
    Task<string[]> ChangePasswordAsync(ClaimsPrincipal principal, string? current, string password);
    Task<AuthenticatorSetup> GetSetupAsync(ClaimsPrincipal principal);
    Task<string[]?> EnableTwoFactorAsync(ClaimsPrincipal principal, string code);
    Task<bool> DisableTwoFactorAsync(ClaimsPrincipal principal);
    Task<string[]> NewRecoveryCodesAsync(ClaimsPrincipal principal);
    Task<string> GetPasskeyCreationAsync(ClaimsPrincipal principal);
    Task<bool> AddPasskeyAsync(ClaimsPrincipal principal, string credential, string? name);
    Task RemovePasskeyAsync(ClaimsPrincipal principal, string id);
    Task<bool> AddLoginAsync(ClaimsPrincipal principal);
    Task<bool> RemoveLoginAsync(ClaimsPrincipal principal, string provider, string key);
    Task RevokeSessionAsync(ClaimsPrincipal principal, Guid id);
    Task RevokeOtherSessionsAsync(ClaimsPrincipal principal);
    Task<Dictionary<string, object?>> GetPersonalDataAsync(ClaimsPrincipal principal);
    Task DeleteAsync(ClaimsPrincipal principal);
}

/// <summary>How the account was secured after "This was not me".</summary>
public enum NotMeResult
{
    /// <summary>A link to set a password was sent.</summary>
    LinkSent,

    /// <summary>Everybody is signed out, and nothing can be sent.</summary>
    SignedOut,

    /// <summary>The email address is no longer the one the notice went to.</summary>
    Locked,
}

internal enum SignInStatus { Failed, Done, TwoFactor, SetUpTwoFactor }

internal sealed record SignInStep(SignInStatus Status, string? SetupToken = null)
{
    public static readonly SignInStep Failed = new(SignInStatus.Failed);
}

/// <param name="Email">What the provider says the address is, when the login is new.</param>
internal sealed record ExternalStep(SignInStep Step, string? Email = null, bool IsNew = false);

/// <summary>What the pages can offer.</summary>
public sealed record Features(
    bool Email, bool Registration, bool ConfirmationRequired, bool Passkeys, bool TwoFactor, bool Phone, bool Sessions,
    bool Deletion, bool Apps, IReadOnlyList<ExternalProvider> Providers);

/// <summary>An external login.</summary>
public sealed record ExternalProvider(string Name, string Title);

/// <summary>The key for an authenticator app, and an SVG picture of it.</summary>
public sealed record AuthenticatorSetup(string Key, string QrCode);

/// <summary>The signed-in user.</summary>
public sealed record Profile(
    string Id, string? UserName, string? Email, bool EmailConfirmed, string? Phone, bool HasPassword, bool TwoFactorEnabled,
    bool TwoFactorRequired, int RecoveryCodes, IReadOnlyList<PasskeyInfo> Passkeys, IReadOnlyList<LoginInfo> Logins,
    IReadOnlyList<UserSession> Sessions);

/// <summary>A passkey of the user.</summary>
public sealed record PasskeyInfo(string Id, string? Name, DateTimeOffset CreatedAt);

/// <summary>An external login of the user.</summary>
public sealed record LoginInfo(string Provider, string Key, string Title);
