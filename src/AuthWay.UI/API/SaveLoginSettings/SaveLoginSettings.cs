using Kododo.AuthWay.Settings;
using Kododo.Reiho.AspNetCore.API;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.UI.API.SaveLoginSettings;

internal record SaveLoginSettings(
    bool? AllowRegistration,
    bool RequireConfirmedEmail,
    bool? AllowDeletion,
    int PasswordLength,
    int MaxFailedAttempts,
    int LockoutMinutes,
    int ReauthenticationMinutes,
    bool? Passkeys,
    string[]? DisabledProviders) : IRequest;

internal sealed class SaveLoginSettingsHandler(
    PanelOptions options, Directory directory, IHttpContextAccessor http, IServiceProvider services) : IRequestHandler<SaveLoginSettings>
{
    public async Task HandleAsync(SaveLoginSettings request, CancellationToken cancellationToken)
    {
        if (!options.LoginSettings || services.GetService<ILoginSettings>() is not { } settings)
            throw RequestException.NotFound("The panel does not change the settings of signing in here.");
        await Failures.Translate(() => settings.SaveAsync(
            new LoginSettings(
                request.AllowRegistration, request.RequireConfirmedEmail, request.AllowDeletion, request.PasswordLength,
                request.MaxFailedAttempts, request.LockoutMinutes, request.ReauthenticationMinutes, request.Passkeys,
                request.DisabledProviders ?? []),
            directory.Users.GetUserId(http.HttpContext!.User),
            cancellationToken));
    }
}
