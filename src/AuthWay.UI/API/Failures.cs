using Kododo.AuthWay.Identity;
using Kododo.Reiho.AspNetCore.API;
using Microsoft.AspNetCore.Http;

namespace Kododo.AuthWay.UI.API;

/// <summary>Failures of the directories as problem responses.</summary>
internal static class Failures
{
    public static async Task<T> Translate<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (DirectoryException e)
        {
            throw ToRequestException(e);
        }
    }

    public static Task Translate(Func<Task> action) =>
        Translate(async () =>
        {
            await action();
            return true;
        });

    private static RequestException ToRequestException(DirectoryException e) => e.Error switch
    {
        DirectoryError.NotFound => RequestException.NotFound(e.Message),
        DirectoryError.Conflict => RequestException.Conflict(e.Message),
        DirectoryError.NotSupported => new RequestException(e.Message, StatusCodes.Status501NotImplemented),
        _ => new RequestException(e.Message) { Errors = e.Errors },
    };
}
