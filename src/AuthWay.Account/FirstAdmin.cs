using System.Security.Cryptography;
using System.Text;
using Kododo.AuthWay.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kododo.AuthWay.Account;

/// <summary>A link in the log that creates the first administrator, as long as there is none.</summary>
internal abstract class FirstAdmin : IHostedLifecycleService
{
    /// <summary>The token of the link, while it is valid.</summary>
    internal string? Token { get; private protected set; }

    public abstract Task<bool> IsValidAsync(string? token);

    /// <returns>Why the administrator was not created; empty when they were.</returns>
    public abstract Task<string[]> CreateAsync(string? token, string email, string password);

    public abstract Task StartedAsync(CancellationToken cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class FirstAdmin<TUser, TRole, TKey>(
    IServiceScopeFactory scopes, AccountOptions options, AccountTexts texts, ILogger<FirstAdmin> logger) : FirstAdmin
    where TUser : IdentityUser<TKey>
    where TRole : IdentityRole<TKey>
    where TKey : IEquatable<TKey>
{
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>When everything else has started, also the migrations.</summary>
    public override async Task StartedAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (await ExistsAsync(scope.ServiceProvider))
                return;
            Token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            logger.LogWarning(
                "Nobody has the role {Role}. Create the first administrator at {Link}. The link works once, until the application stops.",
                options.FirstAdminRole, $"{options.PublicUrl}{options.Path}/first-admin?token={Token}");
        }
        catch (Exception e)
        {
            logger.LogError(e, "AuthWay could not check whether there is an administrator.");
        }
    }

    public override async Task<bool> IsValidAsync(string? token)
    {
        if (!Matches(token))
            return false;
        await using var scope = scopes.CreateAsyncScope();
        return !await ExistsAsync(scope.ServiceProvider);
    }

    public override async Task<string[]> CreateAsync(string? token, string email, string password)
    {
        await _one.WaitAsync();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (!Matches(token) || await ExistsAsync(scope.ServiceProvider))
                return [texts["This link is no longer valid."]];

            var users = scope.ServiceProvider.GetRequiredService<UserManager<TUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<TRole>>();
            var user = Activator.CreateInstance<TUser>();
            user.UserName = email;
            user.Email = email;
            user.EmailConfirmed = true;
            var created = await users.CreateAsync(user, password);
            if (!created.Succeeded)
                return texts.Of(created, users.Options);

            var role = options.FirstAdminRole!;
            var result = IdentityResult.Success;
            if (!await roles.RoleExistsAsync(role))
            {
                var newRole = Activator.CreateInstance<TRole>();
                newRole.Name = role;
                result = await roles.CreateAsync(newRole);
            }
            if (result.Succeeded)
                result = await users.AddToRoleAsync(user, role);
            if (!result.Succeeded)
            {
                await users.DeleteAsync(user);
                return texts.Of(result, users.Options);
            }
            Token = null;
            return [];
        }
        finally
        {
            _one.Release();
        }
    }

    private bool Matches(string? token) =>
        token is not null && Token is { } expected
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(expected));

    /// <summary>Someone has the role, or a group does.</summary>
    private async Task<bool> ExistsAsync(IServiceProvider services)
    {
        var roles = services.GetRequiredService<RoleManager<TRole>>();
        if (await roles.FindByNameAsync(options.FirstAdminRole!) is not { } role)
            return false;
        if ((await services.GetRequiredService<UserManager<TUser>>().GetUsersInRoleAsync(role.Name!)).Count > 0)
            return true;
        return services.GetService<AuthWayDbContext<TKey>>() is { } context
            && await context.GroupRoles.AnyAsync(r => r.RoleId.Equals(role.Id));
    }
}
