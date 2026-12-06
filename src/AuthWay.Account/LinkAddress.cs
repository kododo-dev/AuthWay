using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Kododo.AuthWay.Account;

/// <summary>
/// Whether links in emails have an address that whoever sends a request cannot choose. Without one the account pages
/// send no links, as anyone could ask for a password reset of someone else with another host in the request and have
/// the email link with a valid token point to their own server.
/// </summary>
internal static class LinkAddress
{
    public static bool IsKnown(AccountOptions options, IHostEnvironment environment, IServiceProvider services) =>
        options.PublicUrl is not null
        || environment.IsDevelopment()
        || HostsAreFiltered(services) && !ForwardedHostIsOpen(services);

    /// <summary>Whether the host filtering of ASP.NET Core rejects requests with another host.</summary>
    public static bool HostsAreLimited(IEnumerable<string>? allowedHosts) =>
        allowedHosts?.Select(h => h.Trim()).Where(h => h.Length > 0).ToArray() is { Length: > 0 } hosts
        && !hosts.Any(IsAnyHost);

    /// <summary>The values with which the host filtering allows every host.</summary>
    private static bool IsAnyHost(string host) => host is "*" or "[::]" or "0.0.0.0";

    /// <summary>
    /// The host filtering runs, as with <c>WebApplication.CreateBuilder</c> or <c>CreateSlimBuilder</c>, and allows
    /// only some hosts. Without it, e.g. with <c>CreateEmptyBuilder</c>, <c>AllowedHosts</c> does nothing; neither does
    /// <c>AddHostFiltering</c> alone, as only <c>UseHostFiltering</c> adds the middleware, which cannot be seen here.
    /// </summary>
    private static bool HostsAreFiltered(IServiceProvider services) =>
        (services.GetService<HostFilteringCheck>() ?? new HostFilteringCheck(services)).IsOn
        && HostsAreLimited(services.GetService<IOptionsMonitor<HostFilteringOptions>>()?.CurrentValue.AllowedHosts);

    /// <summary>
    /// <c>UseForwardedHeaders</c> takes the host from <c>X-Forwarded-Host</c> after the host filtering checked the one of
    /// the request, so only its own list of hosts limits it.
    /// </summary>
    private static bool ForwardedHostIsOpen(IServiceProvider services) =>
        services.GetService<IOptions<ForwardedHeadersOptions>>()?.Value is { } forwarded
        && forwarded.ForwardedHeaders.HasFlag(ForwardedHeaders.XForwardedHost)
        && !HostsAreLimited(forwarded.AllowedHosts);

    /// <summary>
    /// Whether the host of the request, as the application sees it after <c>UseForwardedHeaders</c>, is one of
    /// <c>AllowedHosts</c>, matched as the host filtering matches them: <c>*.example.com</c> for the hosts below, any
    /// port. The last check before a link with this host goes into an email: options given to <c>UseForwardedHeaders</c>
    /// directly cannot be seen beforehand. With no hosts set, as in Development, any host. With <c>X-Forwarded-Host</c>
    /// and <c>ForwardedHeadersOptions.AllowedHosts</c> also the hosts of that list: the proxy passes the public host,
    /// which <c>UseForwardedHeaders</c> takes only from that list.
    /// </summary>
    public static bool RequestHostIsAllowed(HttpRequest request, IServiceProvider services)
    {
        var hosts = Hosts(services.GetService<IOptionsMonitor<HostFilteringOptions>>()?.CurrentValue.AllowedHosts);
        if (hosts.Count == 0 || hosts.Any(IsAnyHost))
            return true;
        if (!request.Host.HasValue)
            return false;
        if (Matches(request.Host, hosts))
            return true;
        return services.GetService<IOptions<ForwardedHeadersOptions>>()?.Value is { } forwarded
            && forwarded.ForwardedHeaders.HasFlag(ForwardedHeaders.XForwardedHost)
            && HostsAreLimited(forwarded.AllowedHosts)
            && Matches(request.Host, Hosts(forwarded.AllowedHosts));
    }

    private static List<string> Hosts(IEnumerable<string>? allowedHosts) =>
        allowedHosts?
            .Select(h => h.Trim()).Where(h => h.Length > 0)
            .Select(h => new HostString(h).ToUriComponent())
            .ToList() ?? [];

    private static bool Matches(HostString host, List<string> hosts) =>
        HostString.MatchesAny(host.Value!, [.. hosts.Select(h => new StringSegment(h))]);
}

/// <summary>
/// Whether the host filtering runs: only the startup filter of <c>CreateBuilder</c> and <c>CreateSlimBuilder</c> shows
/// it. Found once, as the services do not change.
/// </summary>
internal sealed class HostFilteringCheck(IServiceProvider services)
{
    private readonly Lazy<bool> _on = new(() =>
        // The host resolves the startup filters from the root provider too.
        services.GetServices<IStartupFilter>().Any(f => f.GetType().Name == "HostFilteringStartupFilter"));

    public bool IsOn => _on.Value;
}

/// <summary>Tells at the start, and not only when an email is missing, that the pages send no links.</summary>
internal sealed class LinkAddressCheck(
    IServiceScopeFactory scopes,
    AccountOptions options,
    IHostEnvironment environment,
    Type userType,
    ILogger<LinkAddressCheck> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // A scope: the senders, and the startup filters, may be scoped, which Development checks.
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        if (LinkAddress.IsKnown(options, environment, services))
            return Task.CompletedTask;
        var canSend = services.GetService(typeof(IEmailSender<>).MakeGenericType(userType)) is { } sender
                && !sender.GetType().Name.StartsWith("DefaultMessageEmailSender", StringComparison.Ordinal)
            || services.GetService<Microsoft.AspNetCore.Identity.UI.Services.IEmailSender>() is { } other
                && other is not Microsoft.AspNetCore.Identity.UI.Services.NoOpEmailSender;
        if (canSend)
            logger.LogWarning(
                "The account pages send no emails with links: set AccountOptions.PublicUrl, or AllowedHosts to the hosts " +
                "of the application. With X-Forwarded-Host also ForwardedHeadersOptions.AllowedHosts.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
