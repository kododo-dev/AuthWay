using Kododo.AuthWay.Events;
using Kododo.Reiho.AspNetCore.API;

namespace Kododo.AuthWay.UI.API.GetActivity;

/// <summary>Sign-ins and failed sign-ins in each hour of the last day, the oldest first, for the overview.</summary>
internal record GetActivity : IRequest<Activity>;

/// <param name="From">The start of the first hour.</param>
internal sealed record Activity(DateTime From, int[] SignIns, int[] Failed);

internal sealed class GetActivityHandler(IEventDirectory events) : IRequestHandler<GetActivity, Activity>
{
    private const int Hours = 24;

    public Task<Activity> HandleAsync(GetActivity request, CancellationToken cancellationToken) =>
        Failures.Translate(async () =>
        {
            var now = DateTime.UtcNow;
            var from = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc).AddHours(1 - Hours);
            var counts = await events.CountByHourAsync(
                [SecurityEventTypes.SignedIn, SecurityEventTypes.SignInFailed], from, Hours, cancellationToken);
            return new Activity(from, counts[SecurityEventTypes.SignedIn], counts[SecurityEventTypes.SignInFailed]);
        });
}
