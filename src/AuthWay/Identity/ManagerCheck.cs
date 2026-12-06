using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kododo.AuthWay.Identity;

/// <summary>Warns when some events cannot be recorded, because the application has managers of its own.</summary>
internal sealed class ManagerCheck<TUser>(IServiceScopeFactory scopes, ILogger<ManagerCheck<TUser>> logger) : IHostedService
    where TUser : class
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider.GetRequiredService<IServiceProviderIsService>();
        if (services.IsService(typeof(UserManager<TUser>))
            && scope.ServiceProvider.GetRequiredService<UserManager<TUser>>() is not RecordingUserManager<TUser>)
            Warn("changes of passwords, emails, two-factor authentication and roles", nameof(UserManager<TUser>));
        if (services.IsService(typeof(SignInManager<TUser>))
            && scope.ServiceProvider.GetRequiredService<SignInManager<TUser>>() is not RecordingSignInManager<TUser>)
            Warn("failed sign-ins", nameof(SignInManager<TUser>));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void Warn(string what, string manager) => logger.LogWarning(
        "AuthWay does not record {What} made by the application: it has a {Manager} of its own, or registers Identity " +
        "after AddAuthWay. Register Identity before it, or record them with ISecurityEvents.",
        what, manager);
}
