using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.SignOutEverywhere;

internal record SignOutEverywhere([Required] string Id) : IRequest;

internal sealed class SignOutEverywhereHandler(Directory directory) : IRequestHandler<SignOutEverywhere>
{
    public Task HandleAsync(SignOutEverywhere request, CancellationToken cancellationToken) =>
        directory.Call(d => d.SignOutEverywhereAsync(request.Id, cancellationToken));
}
