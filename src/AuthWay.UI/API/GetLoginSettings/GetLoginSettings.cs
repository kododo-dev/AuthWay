using Kododo.AuthWay.Settings;
using Kododo.Reiho.AspNetCore.API;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.UI.API.GetLoginSettings;

internal record GetLoginSettings : IRequest<LoginSettingsInfo>;

internal sealed class GetLoginSettingsHandler(PanelOptions options, IServiceProvider services) : IRequestHandler<GetLoginSettings, LoginSettingsInfo>
{
    public Task<LoginSettingsInfo> HandleAsync(GetLoginSettings request, CancellationToken cancellationToken) =>
        options.LoginSettings && services.GetService<ILoginSettings>() is { } settings
            ? settings.GetAsync(cancellationToken)
            : throw RequestException.NotFound("The panel does not change the settings of signing in here.");
}
