using Microsoft.AspNetCore.Http;

namespace Kododo.AuthWay.Events;

/// <summary>The address and the browser of a request, cut to what the columns hold; nothing when switched off.</summary>
internal sealed class ClientDetails(AuthWayOptions options)
{
    public string? IpAddress(HttpContext? context)
    {
        if (!options.RecordClientDetails || context?.Connection.RemoteIpAddress is not { } address)
            return null;
        return Text.Cut((address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString(), 64);
    }

    public string? UserAgent(HttpContext? context) =>
        options.RecordClientDetails && context?.Request.Headers.UserAgent.ToString() is { Length: > 0 } agent
            ? Text.Cut(agent, 512)
            : null;
}

internal static class Text
{
    public static string? Cut(string? text, int length) => text?.Length > length ? text[..length] : text;
}
