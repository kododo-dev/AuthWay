using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.SendConfirmation;

internal record SendConfirmation([Required] string Id) : IRequest;

internal sealed class SendConfirmationHandler(Directory directory) : IRequestHandler<SendConfirmation>
{
    public Task HandleAsync(SendConfirmation request, CancellationToken cancellationToken) =>
        directory.Links(l => l.SendConfirmationAsync(request.Id));
}
