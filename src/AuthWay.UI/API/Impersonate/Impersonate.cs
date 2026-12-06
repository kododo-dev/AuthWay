using System.ComponentModel.DataAnnotations;
using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;
using Microsoft.AspNetCore.Http;

namespace Kododo.AuthWay.UI.API.Impersonate;

/// <param name="ReturnUrl">The page of the panel to come back to.</param>
internal record Impersonate([Required] string Id, [Required] string Reason, string? ReturnUrl) : IRequest<Impersonated>;

/// <param name="Url">Where to look at the application as the user.</param>
internal record Impersonated(string Url);

internal sealed class ImpersonateHandler(IImpersonator impersonator, IHttpContextAccessor http) : IRequestHandler<Impersonate, Impersonated>
{
    public async Task<Impersonated> HandleAsync(Impersonate request, CancellationToken cancellationToken)
    {
        await Failures.Translate(() => impersonator.StartAsync(request.Id, request.Reason, request.ReturnUrl, cancellationToken));
        return new Impersonated($"{http.HttpContext!.Request.PathBase}/");
    }
}
