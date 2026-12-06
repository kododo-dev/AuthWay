using System.Text.Json;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;

#pragma warning disable CS1591 // The pages: the application may replace their views, not their models.

namespace Kododo.AuthWay.Account.Pages;

/// <summary>
/// The pages of the signed-in user, with Identity's cookie whatever the application's default scheme is. What would
/// let the thief of a session keep the account asks for the password. A user without one has to have signed in
/// lately (<see cref="AuthWayOptions.ReauthenticationTime"/>, and 10 minutes when that is zero).
/// </summary>
[Authorize(AuthenticationSchemes = "Identity.Application")]
public abstract class ManagePage : AccountPage
{
    public Profile Profile { get; private set; } = null!;

    /// <summary>It is an administrator, not the user.</summary>
    public bool Impersonated => HttpContext.GetImpersonation() is not null;

    [BindProperty]
    public string? CurrentPassword { get; set; }

    /// <summary>The user has no password and signed in too long ago to change how they sign in.</summary>
    public bool SignInAgain { get; private set; }

    public override async Task OnPageHandlerExecutionAsync(
        PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        if (await Account.GetProfileAsync(User) is not { } profile)
        {
            // Deleted meanwhile.
            await Account.SignOutAsync();
            context.Result = RedirectToPage("/Login");
            return;
        }
        Profile = profile;
        SignInAgain = !profile.HasPassword && !await Account.IsSignInRecentAsync();
        // An administrator who acts as the user may look at the overview, and nothing else.
        if (Impersonated && (this is not IndexModel || !HttpMethods.IsGet(Request.Method)))
        {
            context.Result = RedirectToPage("/Manage/Index");
            return;
        }
        await base.OnPageHandlerExecutionAsync(context, next);
    }

    protected Task<bool> CheckPasswordAsync() => Account.CheckPasswordAsync(User, CurrentPassword);

    /// <summary>Why <see cref="CheckPasswordAsync"/> said no.</summary>
    protected string Unconfirmed => Profile.HasPassword ? "The password is wrong." : "Sign in again to confirm it is you.";

    /// <summary>With what the form has changed.</summary>
    protected async Task<IActionResult> ShowAsync(IEnumerable<string>? errors = null)
    {
        Errors.AddRange(errors ?? []);
        Done = Errors.Count == 0;
        Profile = await Account.GetProfileAsync(User) ?? Profile;
        return Page();
    }
}

/// <summary>The overview, with links to the other pages.</summary>
public sealed class IndexModel : ManagePage
{
    /// <summary>The names of the applications with access.</summary>
    public IReadOnlyList<string> Apps { get; private set; } = [];

    public async Task OnGetAsync()
    {
        if (HttpContext.RequestServices.GetService<IConnectedApps>() is { } connected)
            Apps = [.. (await connected.GetAsync(Profile.Id, HttpContext.RequestAborted)).Select(a => a.Name)];
    }
}

public sealed class ProfileModel : ManagePage
{
    [BindProperty]
    public string? Phone { get; set; }

    [BindProperty]
    public string? NewEmail { get; set; }

    public bool EmailSent { get; private set; }

    public void OnGet() => Phone = Profile.Phone;

    public async Task<IActionResult> OnPostAsync() => await ShowAsync(await Account.SetPhoneAsync(User, Phone));

    public async Task<IActionResult> OnPostEmailAsync()
    {
        Phone = Profile.Phone;
        if (Empty(NewEmail) || !NewEmail!.Contains('@'))
            return Fail("The email address is not valid.");
        if (!await CheckPasswordAsync())
            return Fail(Unconfirmed);
        Errors.AddRange(await Account.StartEmailChangeAsync(User, NewEmail.Trim()));
        EmailSent = Errors.Count == 0;
        return Page();
    }
}

public sealed class PasswordModel : ManagePage
{
    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public string? Repeated { get; set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (Empty(Password))
            return Fail("Fill in all the fields.");
        if (Password != Repeated)
            return Fail("The passwords are different.");
        // Here as well, so that guessing the current one locks the account.
        if (!await CheckPasswordAsync())
            return Fail(Unconfirmed);
        return await ShowAsync(await Account.ChangePasswordAsync(User, CurrentPassword, Password!));
    }
}

public sealed class TwoFactorModel : ManagePage
{
    [BindProperty]
    public string? Code { get; set; }

    public AuthenticatorSetup? Setup { get; private set; }

    public string[]? Codes { get; private set; }

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await CheckPasswordAsync())
            return await FailAsync(Unconfirmed);
        Codes = Empty(Code) ? null : await Account.EnableTwoFactorAsync(User, Code!);
        return Codes is null ? await FailAsync("The code is wrong.") : await ShowAsync();
    }

    public async Task<IActionResult> OnPostDisableAsync()
    {
        if (!await CheckPasswordAsync())
            return await FailAsync(Unconfirmed);
        if (!await Account.DisableTwoFactorAsync(User))
            return await FailAsync("A role you have requires it, so it cannot be turned off.");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCodesAsync()
    {
        if (!await CheckPasswordAsync())
            return await FailAsync(Unconfirmed);
        Codes = await Account.NewRecoveryCodesAsync(User);
        return await ShowAsync();
    }

    private async Task<IActionResult> FailAsync(string text)
    {
        await LoadAsync();
        return Fail(text);
    }

    private async Task LoadAsync()
    {
        if (Features.TwoFactor && !Profile.TwoFactorEnabled)
            Setup = await Account.GetSetupAsync(User);
    }
}

public sealed class PasskeysModel : ManagePage
{
    public void OnGet()
    {
    }

    /// <summary>The options only for the right password; a passkey is accepted only for the options.</summary>
    public async Task<IActionResult> OnPostOptionsAsync()
    {
        if (!Features.Passkeys)
            return NotFound();
        if (!await CheckPasswordAsync())
            return BadRequest(T[Unconfirmed]);
        return Content(await Account.GetPasskeyCreationAsync(User), "application/json");
    }

    public async Task<IActionResult> OnPostAsync(string? credential, string? name)
    {
        if (Empty(credential) || !await Account.AddPasskeyAsync(User, credential!, name))
            return Fail("The passkey was not accepted.");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync(string id)
    {
        if (!await CheckPasswordAsync())
            return Fail(Unconfirmed);
        await Account.RemovePasskeyAsync(User, id);
        return RedirectToPage();
    }
}

public sealed class LoginsModel : ManagePage
{
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(string provider)
    {
        if (Features.Providers.All(p => p.Name != provider))
            return Fail("Sign-in failed.");
        if (!await CheckPasswordAsync())
            return Fail(Unconfirmed);
        return Challenge(Account.ChallengeExternal(provider, Url.Page("/Manage/Logins", "Callback")!, User), provider);
    }

    public async Task<IActionResult> OnGetCallbackAsync() =>
        await Account.AddLoginAsync(User)
            ? RedirectToPage("/Manage/Logins")
            : Fail("The login was not added. It may belong to another account.");

    public async Task<IActionResult> OnPostRemoveAsync(string provider, string key)
    {
        if (!await CheckPasswordAsync())
            return Fail(Unconfirmed);
        return await Account.RemoveLoginAsync(User, provider, key)
            ? RedirectToPage()
            : Fail("This is your only way to sign in. Set a password first.");
    }
}

public sealed class SessionsModel : ManagePage
{
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        await Account.RevokeSessionAsync(User, id);
        return RedirectToPage("/Manage/Index");
    }

    public async Task<IActionResult> OnPostOthersAsync()
    {
        await Account.RevokeOtherSessionsAsync(User);
        return RedirectToPage("/Manage/Index");
    }
}

public sealed class PersonalDataModel : ManagePage
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The user name, typed to confirm the deletion.</summary>
    [BindProperty]
    public string? Confirmation { get; set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync() => File(
        JsonSerializer.SerializeToUtf8Bytes(await Account.GetPersonalDataAsync(User), Indented),
        "application/json", "personal-data.json");

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!Features.Deletion)
            return NotFound();
        if (!await CheckPasswordAsync())
            return Fail(Unconfirmed);
        if (!string.Equals(Confirmation?.Trim(), Profile.UserName, StringComparison.OrdinalIgnoreCase))
            return Fail("The user name is different.");
        await Account.DeleteAsync(User);
        return LocalRedirect("~/");
    }
}
