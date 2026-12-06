using Kododo.AuthWay.Identity;
using Kododo.AuthWay.Settings;
using Kododo.Reiho.AspNetCore.API;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.UI.API.GetCapabilities;

/// <summary>What the application's Identity supports and the user may do; the panel hides the rest.</summary>
internal record GetCapabilities : IRequest<PanelCapabilities>;

internal sealed record PanelCapabilities(DirectoryCapabilities Directory) : DirectoryCapabilities(Directory)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public DirectoryCapabilities Directory { get; } = Directory;

    public required bool CanEdit { get; init; }

    public required bool CanImpersonate { get; init; }

    /// <summary>The user gets an email about it.</summary>
    public required bool TellsImpersonated { get; init; }

    /// <summary>An administrator acts as the user of the panel.</summary>
    public required ActingAs? ActingAs { get; init; }

    public required bool LoginSettings { get; init; }

    /// <summary>The applications of the OpenID Connect server.</summary>
    public required bool Applications { get; init; }
}

/// <param name="EndUrl">Where a POST ends it.</param>
internal sealed record ActingAs(string? UserName, DateTimeOffset EndsAt, string EndUrl);

internal sealed class GetCapabilitiesHandler(
    Directory directory, PanelOptions options, IImpersonator impersonator, IHttpContextAccessor http, IServiceProvider services)
    : IRequestHandler<GetCapabilities, PanelCapabilities>
{
    public async Task<PanelCapabilities> HandleAsync(GetCapabilities request, CancellationToken cancellationToken)
    {
        var context = http.HttpContext!;
        return new PanelCapabilities(directory.Users.Capabilities)
        {
            CanEdit = await PanelFilter.CanEditAsync(context),
            CanImpersonate = await impersonator.IsAllowedAsync(cancellationToken),
            TellsImpersonated = services.GetService<IAccountLinks>()?.CanNotify is true,
            ActingAs = context.GetImpersonation() is { } impersonation && services.GetService<IAccountSettings>() is { } account
                ? new ActingAs(context.User.Identity?.Name, impersonation.EndsAt, $"{context.Request.PathBase}{account.Path}/impersonation/end")
                : null,
            LoginSettings = options.LoginSettings && services.GetService<ILoginSettings>() is not null,
            Applications = options.Applications && services.GetService<IServerAdmin>() is not null,
        };
    }
}
