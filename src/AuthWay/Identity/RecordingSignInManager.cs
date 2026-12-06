using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay.Identity;

/// <summary>
/// The application's SignInManager, when it has none of its own: records failed attempts. Successful ones are recorded
/// by <see cref="Events.RecordedAuthentication"/>.
/// </summary>
internal sealed class RecordingSignInManager<TUser>(
    UserManager<TUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<TUser> claimsFactory,
    IOptions<IdentityOptions> options,
    ILogger<SignInManager<TUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<TUser> confirmation,
    ISecurityEvents events)
    : SignInManager<TUser>(userManager, contextAccessor, claimsFactory, options, logger, schemes, confirmation)
    where TUser : class
{
    private bool _userFound;

    public override async Task<SignInResult> PasswordSignInAsync(
        string userName, string password, bool isPersistent, bool lockoutOnFailure)
    {
        _userFound = false;
        var result = await base.PasswordSignInAsync(userName, password, isPersistent, lockoutOnFailure);
        // Without the name: people type their password there by mistake.
        if (!result.Succeeded && !_userFound)
            await events.RecordAsync(new SecurityEvent(
                SecurityEventTypes.SignInFailed, Details: new Dictionary<string, string?> { ["reason"] = "unknown user" }));
        return result;
    }

    public override async Task<SignInResult> CheckPasswordSignInAsync(TUser user, string password, bool lockoutOnFailure)
    {
        _userFound = true;
        var result = await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure);
        if (!result.Succeeded && !result.RequiresTwoFactor)
            await RecordAsync(user, result, "password");
        return result;
    }

    public override async Task<SignInResult> PasskeySignInAsync(string credentialJson)
    {
        var result = await base.PasskeySignInAsync(credentialJson);
        if (!result.Succeeded && !result.RequiresTwoFactor)
            await events.RecordAsync(new SecurityEvent(
                SecurityEventTypes.SignInFailed, Details: new Dictionary<string, string?> { ["reason"] = "wrong passkey" }));
        return result;
    }

    public override async Task<SignInResult> TwoFactorSignInAsync(
        string provider, string code, bool isPersistent, bool rememberClient) =>
        await CheckTwoFactor(await base.TwoFactorSignInAsync(provider, code, isPersistent, rememberClient));

    public override async Task<SignInResult> TwoFactorAuthenticatorSignInAsync(
        string code, bool isPersistent, bool rememberClient) =>
        await CheckTwoFactor(await base.TwoFactorAuthenticatorSignInAsync(code, isPersistent, rememberClient));

    public override async Task<SignInResult> TwoFactorRecoveryCodeSignInAsync(string recoveryCode) =>
        await CheckTwoFactor(await base.TwoFactorRecoveryCodeSignInAsync(recoveryCode));

    private async Task<SignInResult> CheckTwoFactor(SignInResult result)
    {
        if (!result.Succeeded && await GetTwoFactorAuthenticationUserAsync() is { } user)
            await RecordAsync(user, result, "second factor");
        return result;
    }

    private async Task RecordAsync(TUser user, SignInResult result, string wrong) =>
        await events.RecordAsync(new SecurityEvent(
            SecurityEventTypes.SignInFailed,
            await UserManager.GetUserIdAsync(user),
            await UserManager.GetUserNameAsync(user),
            new Dictionary<string, string?>
            {
                ["reason"] = result.IsLockedOut ? "locked" : result.IsNotAllowed ? "not allowed" : $"wrong {wrong}",
            }));
}
