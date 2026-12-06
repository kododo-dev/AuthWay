using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetSessions;

/// <summary>The sessions of the user, the last used first.</summary>
internal record GetSessions(string UserId) : IRequest<UserSession[]>;

internal sealed class GetSessionsHandler(IUserSessions sessions) : IRequestHandler<GetSessions, UserSession[]>
{
    public async Task<UserSession[]> HandleAsync(GetSessions request, CancellationToken cancellationToken) =>
        [.. await sessions.GetAsync(request.UserId, cancellationToken)];
}
