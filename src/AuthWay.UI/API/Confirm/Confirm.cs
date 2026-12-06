using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.Confirm;

/// <summary>The user says once more who they are, with one of these.</summary>
/// <param name="Credential">The answer of a passkey, as JSON.</param>
internal record Confirm(string? Password, string? Credential) : IRequest;

internal sealed class ConfirmHandler(IReauthentication reauthentication) : IRequestHandler<Confirm>
{
    public async Task HandleAsync(Confirm request, CancellationToken cancellationToken)
    {
        if (!await reauthentication.ConfirmAsync(request.Password, request.Credential))
            throw new RequestException(request.Credential is null ? "The password is wrong." : "The passkey was not accepted.");
    }
}
