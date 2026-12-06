using System.Globalization;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kododo.AuthWay.Account;

/// <summary>Sends AuthWay's own emails, when the application can send any.</summary>
internal sealed class AccountMailer(
    IServiceProvider services, AccountOptions options, AccountTexts texts, IHostEnvironment environment)
{
    // Not the one Identity registers when the application has none, which sends nothing.
    private IEmailSender? Sender => services.GetService<IEmailSender>() is { } sender and not NoOpEmailSender ? sender : null;

    public bool CanSend => Sender is not null;

    public string Title => options.Title ?? environment.ApplicationName;

    public Task SendAsync(string to, AccountMail mail) =>
        Sender is { } sender
            ? sender.SendEmailAsync(to, mail.Subject, mail.Html(
                Title, texts["This message is about your account in {0}.", Title], options.AccentColor, Logo(),
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName))
            : Task.CompletedTask;

    /// <summary>Mail programs do not show SVG, and need a whole address.</summary>
    private string? Logo()
    {
        if (options.LogoUrl is not { } url || url.Split('?')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return null;
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return url;
        return options.PublicUrl is { } root && url.StartsWith("~/", StringComparison.Ordinal) ? root + url[1..] : null;
    }
}
