using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.RevokeSession;

/// <summary>Ends one session of the user at once.</summary>
internal record RevokeSession([Required] string UserId, Guid SessionId) : IRequest;

internal sealed class RevokeSessionHandler(Directory directory) : IRequestHandler<RevokeSession>
{
    public Task HandleAsync(RevokeSession request, CancellationToken cancellationToken) =>
        directory.Call(d => d.RevokeSessionAsync(request.UserId, request.SessionId, cancellationToken));
}
