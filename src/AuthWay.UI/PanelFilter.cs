using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.UI;

/// <summary>
/// Decides about every request of the panel's API: whether the user may change anything, and whether to ask first who
/// they are. Whatever is not on a list here counts as an important change.
/// </summary>
internal sealed class PanelFilter : IEndpointFilter
{
    /// <summary>The panel asks for a confirmation and sends the request again.</summary>
    public const int ConfirmationStatus = StatusCodes.Status428PreconditionRequired;

    private const string Read = "Get";

    /// <summary>Changes that give nobody access and lose nothing.</summary>
    private static readonly HashSet<string> Light = new(StringComparer.OrdinalIgnoreCase)
    {
        "LockUser", "UnlockUser", "SendPasswordLink", "SendConfirmation", "RevokeSession", "SignOutEverywhere",
        "CreateGroup", "UpdateGroup", "CreateRole", "RevokeAppUser", "CreateKey",
    };

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var name = RequestName(http);
        var read = IsRead(name);
        if (read)
            ImpersonationTicket.SetRead(http);
        // Confirming who they are checks itself.
        if (read || name.Equals("Confirm", StringComparison.OrdinalIgnoreCase))
            return await next(context);

        if (http.GetImpersonation() is not null)
            return ActingAs();
        // Acting as someone has a permission of its own.
        if (!name.Equals("Impersonate", StringComparison.OrdinalIgnoreCase) && !await CanEditAsync(http))
            return Results.Problem("You may only look here.", statusCode: StatusCodes.Status403Forbidden);
        if (!Light.Contains(name) && await AskAsync(http) is { } question)
            return question;
        return await next(context);
    }

    /// <summary>The answer that asks who the user is; <c>null</c> when it is known.</summary>
    public static async Task<IResult?> AskAsync(HttpContext http) =>
        await http.RequestServices.GetRequiredService<IReauthentication>().GetNeededAsync() is { } methods
            ? Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    ["confirm"] = [.. new[] { methods.Password ? "password" : null, methods.Passkey ? "passkey" : null }.OfType<string>()],
                },
                statusCode: ConfirmationStatus)
            : null;

    public static IResult ActingAs() =>
        Results.Problem("You are on someone else's account; go back to yours first.", statusCode: StatusCodes.Status409Conflict);

    public static string RequestName(HttpContext http) =>
        (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText?.Split('/')[^1] ?? "";

    public static bool IsRead(string name) => name.StartsWith(Read, StringComparison.OrdinalIgnoreCase);

    public static async Task<bool> CanEditAsync(HttpContext http)
    {
        if (http.GetImpersonation() is not null)
            return false;
        return http.RequestServices.GetRequiredService<PanelOptions>().EditPermission is not { } permission
            || await http.RequestServices.GetRequiredService<IPermissionChecker>().HasPermissionAsync(http.User, permission, http.RequestAborted);
    }
}

/// <summary>The same for the API of the administrators of groups: every change is an important one.</summary>
internal sealed class GroupAdminFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var name = PanelFilter.RequestName(http);
        if (PanelFilter.IsRead(name))
        {
            ImpersonationTicket.SetRead(http);
            return await next(context);
        }
        if (name.Equals("Confirm", StringComparison.OrdinalIgnoreCase))
            return await next(context);
        if (http.GetImpersonation() is not null)
            return PanelFilter.ActingAs();
        return await PanelFilter.AskAsync(http) ?? await next(context);
    }
}
