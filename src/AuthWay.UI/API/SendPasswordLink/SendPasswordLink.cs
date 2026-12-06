using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.SendPasswordLink;

/// <summary>Sends the user a link to set a password: an invitation or a reset.</summary>
internal record SendPasswordLink([Required] string Id) : IRequest;

internal sealed class SendPasswordLinkHandler(Directory directory) : IRequestHandler<SendPasswordLink>
{
    public Task HandleAsync(SendPasswordLink request, CancellationToken cancellationToken) =>
        directory.Links(l => l.SendPasswordLinkAsync(request.Id));
}
