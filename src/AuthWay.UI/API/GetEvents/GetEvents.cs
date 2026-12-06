using Kododo.AuthWay.Events;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetEvents;

/// <summary>A page of security events, the newest first.</summary>
/// <param name="UserId">Only what happened to the user or was done by them.</param>
/// <param name="Category">The first part of the type, e.g. <c>signin</c>.</param>
internal record GetEvents(
    string? UserId, string? Category, DateTimeOffset? From, DateTimeOffset? To, int Page = 1, int PageSize = 50) : IRequest<EventPage>;

internal sealed class GetEventsHandler(IEventDirectory events) : IRequestHandler<GetEvents, EventPage>
{
    public Task<EventPage> HandleAsync(GetEvents request, CancellationToken cancellationToken) =>
        Failures.Translate(() => events.FindAsync(
            new EventQuery(request.UserId, request.Category, request.From, request.To, request.Page, request.PageSize),
            cancellationToken));
}
