using System.ComponentModel.DataAnnotations;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.CreatePasswordLink;

/// <summary>A link to set a password, for the administrator to hand over.</summary>
internal record CreatePasswordLink([Required] string Id) : IRequest<LinkResult>;

internal sealed record LinkResult(string Link);

internal sealed class CreatePasswordLinkHandler(Directory directory) : IRequestHandler<CreatePasswordLink, LinkResult>
{
    public Task<LinkResult> HandleAsync(CreatePasswordLink request, CancellationToken cancellationToken) =>
        directory.Links(async l => new LinkResult(await l.CreatePasswordLinkAsync(request.Id)));
}
