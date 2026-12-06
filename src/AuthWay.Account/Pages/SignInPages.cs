using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;

#pragma warning disable CS1591 // The pages: the application may replace their views, not their models.

namespace Kododo.AuthWay.Account.Pages;

/// <summary>What the pages have in common.</summary>
public abstract class AccountPage : PageModel
{
    internal IAccountService Account => HttpContext.RequestServices.GetRequiredService<IAccountService>();

    protected AccountTexts T => HttpContext.RequestServices.GetRequiredService<AccountTexts>();

    public Features Features { get; private set; } = null!;

    public List<string> Errors { get; } = [];

    /// <summary>The form was accepted; the page says so instead of showing it.</summary>
    public bool Done { get; protected set; }

    /// <summary>Where to go after signing in, within the application.</summary>
    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public override async Task OnPageHandlerExecutionAsync(
        PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        // Links with tokens: not into caches, other sites' logs or frames.
        var headers = Response.Headers;
        headers.CacheControl = "no-cache, no-store";
        headers.Pragma = "no-cache";
        // Not no-referrer: it takes the Origin off the forms, and passkeys are checked against it.
        headers["Referrer-Policy"] = "same-origin";
        headers.ContentSecurityPolicy = "frame-ancestors 'none'";
        Features = await Account.GetFeaturesAsync();
        await next();
    }

    protected IActionResult Back() => LocalRedirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "~/");

    protected IActionResult Fail(string text)
    {
        Errors.Add(T[text]);
        return Page();
    }

    protected IActionResult Finish(IEnumerable<string> errors)
    {
        Errors.AddRange(errors);
        Done = Errors.Count == 0;
        return Page();
    }

    /// <summary>The next page after a step of signing in; <c>null</c> when it failed.</summary>
    internal IActionResult? Next(SignInStep step, bool remember) => step.Status switch
    {
        SignInStatus.Done => Back(),
        SignInStatus.TwoFactor => RedirectToPage("/LoginTwoFactor", new { ReturnUrl, remember }),
        SignInStatus.SetUpTwoFactor => RedirectToPage("/RequiredTwoFactor", new { ReturnUrl, token = step.SetupToken }),
        _ => null,
    };

    protected static bool Empty(params string?[] values) => values.Any(string.IsNullOrWhiteSpace);
}

[AllowAnonymous]
public sealed class LoginModel : AccountPage
{
    [BindProperty]
    public string? Name { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public bool Remember { get; set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (Empty(Name, Password))
            return Fail("Fill in all the fields.");
        return Next(await Account.SignInAsync(Name!.Trim(), Password!, Remember), Remember)
            ?? Fail("Sign-in failed. The name or the password is wrong, or the account cannot sign in now.");
    }

    public async Task<IActionResult> OnPostExternalAsync(string provider)
    {
        // Only a provider that is offered: any other scheme is not for signing in.
        if (Features.Providers.All(p => p.Name != provider))
            return Fail("Sign-in failed.");
        var callback = Url.Page("/ExternalLogin", new { ReturnUrl })!;
        await Task.CompletedTask;
        return Challenge(Account.ChallengeExternal(provider, callback), provider);
    }

    public async Task<IActionResult> OnPostPasskeyOptionsAsync() =>
        Features.Passkeys ? Content(await Account.GetPasskeyRequestAsync(), "application/json") : NotFound();

    public async Task<IActionResult> OnPostPasskeyAsync(string? credential) =>
        !Empty(credential) && await Account.SignInWithPasskeyAsync(credential!) ? Back() : Fail("The passkey was not accepted.");
}

[AllowAnonymous]
public sealed class LoginTwoFactorModel : AccountPage
{
    [BindProperty]
    public string? Code { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool Recovery { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool Remember { get; set; }

    [BindProperty]
    public bool RememberDevice { get; set; }

    public async Task<IActionResult> OnGetAsync() =>
        await Account.IsTwoFactorPendingAsync() ? Page() : RedirectToPage("/Login", new { ReturnUrl });

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await Account.IsTwoFactorPendingAsync())
            return RedirectToPage("/Login", new { ReturnUrl });
        if (!Empty(Code) && await Account.SignInTwoFactorAsync(Code!, Recovery, Remember, RememberDevice))
            return Back();
        return Fail("The code is wrong.");
    }
}

[AllowAnonymous]
public sealed class ExternalLoginModel : AccountPage
{
    [BindProperty]
    public string? Email { get; set; }

    public bool Confirm { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? remoteError)
    {
        if (remoteError is not null)
            return RedirectToPage("/Login", new { ReturnUrl });
        var external = await Account.SignInExternalAsync();
        Email = external.Email;
        return external.IsNew ? Page() : Next(external.Step, false) ?? RedirectToPage("/Login", new { ReturnUrl });
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!Features.Registration)
            return Fail("Registration is closed.");
        if (Empty(Email) || !Email!.Contains('@'))
            return Fail("The email address is not valid.");
        var (errors, confirm) = await Account.RegisterExternalAsync(Email.Trim());
        Confirm = confirm;
        return errors.Length > 0 || confirm ? Finish(errors) : Back();
    }
}

[AllowAnonymous]
public sealed class RegisterModel : AccountPage
{
    [BindProperty]
    public string? Email { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public string? Repeated { get; set; }

    public IActionResult OnGet() => Features.Registration ? Page() : NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!Features.Registration)
            return NotFound();
        if (Empty(Email, Password))
            return Fail("Fill in all the fields.");
        if (!Email!.Contains('@'))
            return Fail("The email address is not valid.");
        if (Password != Repeated)
            return Fail("The passwords are different.");
        var (errors, confirm) = await Account.RegisterAsync(Email.Trim(), Password!);
        return errors.Length > 0 || confirm ? Finish(errors) : Back();
    }
}

[AllowAnonymous]
public sealed class ForgotPasswordModel : AccountPage
{
    [BindProperty]
    public string? Email { get; set; }

    public IActionResult OnGet() => Features.Email ? Page() : NotFound();

    public IActionResult OnPost()
    {
        if (!Features.Email)
            return NotFound();
        if (Empty(Email))
            return Fail("Fill in all the fields.");
        Account.ForgotPassword(Email!.Trim());
        return Finish([]);
    }
}

[AllowAnonymous]
public sealed class ResendConfirmationModel : AccountPage
{
    [BindProperty]
    public string? Email { get; set; }

    public IActionResult OnGet() => Features.Email ? Page() : NotFound();

    public IActionResult OnPost()
    {
        if (!Features.Email)
            return NotFound();
        if (Empty(Email))
            return Fail("Fill in all the fields.");
        Account.ResendConfirmation(Email!.Trim());
        return Finish([]);
    }
}

[AllowAnonymous]
public sealed class ResetPasswordModel : AccountPage
{
    [BindProperty(SupportsGet = true)]
    public string? Id { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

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
        return Finish(await Account.ResetPasswordAsync(Id ?? "", Token ?? "", Password!));
    }
}

/// <summary>Confirmed with a button: programs that check emails open the links in them.</summary>
[AllowAnonymous]
public sealed class ConfirmEmailModel : AccountPage
{
    [BindProperty(SupportsGet = true)]
    public string? Id { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Email { get; set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await Account.ConfirmEmailAsync(Id ?? "", Token ?? "", Email))
            return Fail("This link is no longer valid.");
        return Finish([]);
    }
}

/// <summary>From an email about a sign-in or a change. With a button, as programs that check emails open the links.</summary>
[AllowAnonymous]
public sealed class NotMeModel : AccountPage
{
    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    /// <summary>What the email was about; <c>null</c> when the link is not valid.</summary>
    public string? What { get; private set; }

    public NotMeResult? Result { get; private set; }

    public void OnGet() => Show();

    public async Task OnPostAsync()
    {
        Result = await Account.SecureAsync(Token);
        if (Result is null)
            Show();
    }

    private void Show()
    {
        if (Account.GetNotice(Token) is not { } notice)
            return;
        var time = notice.Time.UtcDateTime.ToString("f");
        What = notice.Type == SecurityEventTypes.SignedIn
            ? T["Someone signed in to your account. Time: {0} (UTC). Device: {1}.", time, notice.Device ?? T["Unknown device"]]
            : T["The security of your account changed. Time: {0} (UTC).", time];
    }
}

[AllowAnonymous]
public sealed class LogoutModel : AccountPage
{
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await Account.SignOutAsync();
        return Back();
    }
}

[AllowAnonymous]
public sealed class RequestErrorModel : AccountPage
{
    /// <summary>For whoever helps the user; only letters, as anyone can write the address.</summary>
    public string? Code { get; private set; }

    public void OnGet(string? error)
    {
        Response.StatusCode = 400;
        Code = error is { Length: > 0 and <= 40 } && error.All(c => char.IsAsciiLetterLower(c) || c == '_') ? error : null;
    }
}

[AllowAnonymous]
public sealed class AccessDeniedModel : AccountPage
{
    public void OnGet() => Response.StatusCode = 403;
}

[AllowAnonymous]
public sealed class RequiredTwoFactorModel : AccountPage
{
    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    [BindProperty]
    public string? Code { get; set; }

    public AuthenticatorSetup? Setup { get; private set; }

    public string[]? Codes { get; private set; }

    public async Task<IActionResult> OnGetAsync() => await ShowAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        Codes = Empty(Code) ? null : await Account.FinishRequiredSetupAsync(Token ?? "", Code!);
        if (Codes is not null)
            return Page();
        Errors.Add(T["The code is wrong."]);
        return await ShowAsync();
    }

    private async Task<IActionResult> ShowAsync()
    {
        Setup = await Account.GetRequiredSetupAsync(Token ?? "");
        return Setup is null ? RedirectToPage("/Login", new { ReturnUrl }) : Page();
    }
}

[AllowAnonymous]
public sealed class FirstAdminModel : AccountPage
{
    private FirstAdmin? Admin => HttpContext.RequestServices.GetService<FirstAdmin>();

    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    [BindProperty]
    public string? Email { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public string? Repeated { get; set; }

    public async Task<IActionResult> OnGetAsync() =>
        Admin is { } admin && await admin.IsValidAsync(Token) ? Page() : NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        if (Admin is not { } admin || !await admin.IsValidAsync(Token))
            return NotFound();
        if (Empty(Email, Password))
            return Fail("Fill in all the fields.");
        if (!Email!.Contains('@'))
            return Fail("The email address is not valid.");
        if (Password != Repeated)
            return Fail("The passwords are different.");
        return Finish(await admin.CreateAsync(Token, Email.Trim(), Password!));
    }
}
