using System.Security.Claims;
using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.UI.API;

/// <summary>The user directory for the panel's handlers: its failures as problem responses, and the acting user.</summary>
internal sealed class Directory(IUserDirectory directory, IHttpContextAccessor http)
{
    public IUserDirectory Users => directory;

    /// <summary>With the account pages.</summary>
    public Task<T> Links<T>(Func<IAccountLinks, Task<T>> action) => Failures.Translate(() => action(
        http.HttpContext?.RequestServices.GetService<IAccountLinks>()
        ?? throw new DirectoryException(DirectoryError.NotSupported, "The application has no account pages: call AddAccountPages.")));

    public Task Links(Func<IAccountLinks, Task> action) => Links(async links =>
    {
        await action(links);
        return true;
    });

    public Task<T> Call<T>(Func<IUserDirectory, Task<T>> action) => Failures.Translate(() => action(directory));

    public Task Call(Func<IUserDirectory, Task> action) => Failures.Translate(() => action(directory));

    /// <summary>Keeps administrators from locking or deleting their own account.</summary>
    public void NotSelf(string id, string message)
    {
        var principal = http.HttpContext?.User ?? new ClaimsPrincipal();
        if (directory.GetUserId(principal) is { } current && string.Equals(current, id, StringComparison.Ordinal))
            throw RequestException.Conflict(message);
    }
}
