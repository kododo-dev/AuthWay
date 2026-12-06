using System.Globalization;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

#pragma warning disable CS1591 // The pages: the application may replace their views, not their models.

namespace Kododo.AuthWay.Account.Pages;

/// <summary>An application asks the signed-in user for access.</summary>
[Authorize(AuthenticationSchemes = "Identity.Application")]
public sealed class ConsentModel : AccountPage
{
    private IConnectedApps? Connected => HttpContext.RequestServices.GetService<IConnectedApps>();

    [BindProperty(SupportsGet = true)]
    public string? Ticket { get; set; }

    internal ConsentQuestion? Question { get; private set; }

    /// <summary>What the application will know and do.</summary>
    public IReadOnlyList<string> Items { get; private set; } = [];

    public string Initials => string.Concat((User.Identity?.Name ?? "").Split('@')[0]
        .Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries).Take(2)
        .Select(x => StringInfo.GetNextTextElement(x).ToUpperInvariant()));

    public async Task<IActionResult> OnGetAsync() => await ReadAsync() ?? Page();

    public async Task<IActionResult> OnPostAsync(bool allow)
    {
        if (await ReadAsync() is { } other)
            return other;
        return Question is null
            ? Page()
            : LocalRedirect(await Connected!.AnswerAsync(Question, User.Identity?.Name, allow, HttpContext.RequestAborted));
    }

    private async Task<IActionResult?> ReadAsync()
    {
        if (Connected?.FindQuestion(Ticket) is not { } question)
            return null;
        // Another user meanwhile, or an administrator who acts as this one: the server decides again.
        var profile = await Account.GetProfileAsync(User);
        if (profile?.Id != question.UserId || HttpContext.GetImpersonation() is not null)
            return LocalRedirect(question.ReturnUrl);
        Question = question;
        Items = [.. Connected.Describe(question.Scopes).Select(s => AppScopes.Text(T, s, profile))];
        return null;
    }
}

/// <summary>The applications with access to the account.</summary>
public sealed class AppsModel : ManagePage
{
    private IConnectedApps? Connected => HttpContext.RequestServices.GetService<IConnectedApps>();

    internal IReadOnlyList<ConnectedApp> Apps { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (Connected is null)
            return NotFound();
        Apps = await Connected.GetAsync(Profile.Id, HttpContext.RequestAborted);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string id)
    {
        if (Connected is null)
            return NotFound();
        await Connected.RevokeAsync(Profile.Id, Profile.UserName, id, HttpContext.RequestAborted);
        return RedirectToPage();
    }

    internal string Describe(ConnectedApp app)
    {
        var parts = app.Scopes.Select(s => AppScopes.Text(T, s)).ToList();
        if (app.AllowedAt is { } allowed)
            parts.Add(T["Allowed on {0}", allowed.ToLocalTime().ToString("d")]);
        else if (app.LastUsedAt is { } used)
            parts.Add(T["Last used: {0}", used.ToLocalTime().ToString("g")]);
        return string.Join(". ", parts);
    }
}

internal static class AppScopes
{
    public static string Text(AccountTexts texts, AppScope scope, Profile? profile = null) => scope switch
    {
        { Description: { } text } => texts[text],
        { Api: { } api } => texts["Uses {0} on your behalf", api],
        { Name: "profile" } => With(texts["Knows your name"], profile?.UserName),
        { Name: "email" } => With(texts["Knows your email"], profile?.Email),
        { Name: "roles" } => texts["Knows your roles"],
        { Name: "offline_access" } => texts["Keeps access when you do not use it"],
        _ => scope.Name,
    };

    private static string With(string text, string? value) => string.IsNullOrEmpty(value) ? text : $"{text}: {value}";
}
