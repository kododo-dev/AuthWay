using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.ResetTwoFactor;

/// <summary>Turns the two-factor authentication of the user off, e.g. when the phone is lost.</summary>
internal record ResetTwoFactor([Required] string Id) : IRequest;

internal sealed class ResetTwoFactorHandler(Directory directory) : IRequestHandler<ResetTwoFactor>
{
    public Task HandleAsync(ResetTwoFactor request, CancellationToken cancellationToken) =>
        directory.Call(d => d.ResetTwoFactorAsync(request.Id, cancellationToken));
}
