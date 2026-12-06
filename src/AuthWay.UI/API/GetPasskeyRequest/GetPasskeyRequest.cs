using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetPasskeyRequest;

/// <summary>What the browser needs to ask for a passkey, for <c>Confirm</c>.</summary>
internal record GetPasskeyRequest : IRequest<PasskeyRequest>;

/// <param name="Options">JSON.</param>
internal record PasskeyRequest(string Options);

internal sealed class GetPasskeyRequestHandler(IReauthentication reauthentication) : IRequestHandler<GetPasskeyRequest, PasskeyRequest>
{
    public async Task<PasskeyRequest> HandleAsync(GetPasskeyRequest request, CancellationToken cancellationToken) =>
        new(await Failures.Translate(reauthentication.GetPasskeyRequestAsync));
}
