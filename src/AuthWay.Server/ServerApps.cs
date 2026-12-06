using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Core;
using OpenIddict.EntityFrameworkCore.Models;

namespace Kododo.AuthWay.Server;

/// <summary>Applications that can be turned off, and that have several secrets at a time, each with its own end.</summary>
internal sealed class ServerApps(
    IOpenIddictApplicationCache<OpenIddictEntityFrameworkCoreApplication<Guid>> cache,
    ILogger<OpenIddictApplicationManager<OpenIddictEntityFrameworkCoreApplication<Guid>>> logger,
    IOptionsMonitor<OpenIddictCoreOptions> options,
    IOpenIddictApplicationStore<OpenIddictEntityFrameworkCoreApplication<Guid>> store,
    TimeProvider time)
    : OpenIddictApplicationManager<OpenIddictEntityFrameworkCoreApplication<Guid>>(cache, logger, options, store)
{
    /// <summary>On the applications of the code, so that those of the panel are left alone.</summary>
    public const string FromCode = "authway:code";

    public const string Disabled = "authway:disabled";

    /// <summary>On an application of the code that the code of an instance no longer has.</summary>
    public const string MissingSince = "authway:missing";

    private const string Secrets = "authway:secrets";

    /// <summary>The names of the roles of an application that calls APIs on its own.</summary>
    private const string RolesProperty = "authway:roles";

    /// <summary>Every endpoint that gives an application anything asks for a permission first.</summary>
    public override async ValueTask<bool> HasPermissionAsync(
        OpenIddictEntityFrameworkCoreApplication<Guid> application, string permission, CancellationToken cancellationToken = default) =>
        !(await GetPropertiesAsync(application, cancellationToken)).ContainsKey(Disabled)
        && await base.HasPermissionAsync(application, permission, cancellationToken);

    public override async ValueTask<bool> ValidateClientSecretAsync(
        OpenIddictEntityFrameworkCoreApplication<Guid> application, string secret, CancellationToken cancellationToken = default)
    {
        var properties = await GetPropertiesAsync(application, cancellationToken);
        if (!properties.ContainsKey(Secrets))
            return await base.ValidateClientSecretAsync(application, secret, cancellationToken);
        var hash = Hash(secret);
        var now = time.GetUtcNow();
        return Read(properties).Any(s =>
            s.ExpiresAt > now
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(s.Hash), Encoding.ASCII.GetBytes(hash)));
    }

    public static StoredSecret[] Read(IReadOnlyDictionary<string, JsonElement> properties) =>
        properties.TryGetValue(Secrets, out var json) ? json.Deserialize<StoredSecret[]>() ?? [] : [];

    public static void Write(IDictionary<string, JsonElement> properties, IEnumerable<StoredSecret> secrets) =>
        properties[Secrets] = JsonSerializer.SerializeToElement(secrets.ToArray());

    public static string[] ReadRoles(IReadOnlyDictionary<string, JsonElement> properties) =>
        properties.TryGetValue(RolesProperty, out var json) ? json.Deserialize<string[]>() ?? [] : [];

    public static void WriteRoles(IDictionary<string, JsonElement> properties, IEnumerable<string> roles)
    {
        var list = roles.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (list.Length == 0)
            properties.Remove(RolesProperty);
        else
            properties[RolesProperty] = JsonSerializer.SerializeToElement(list);
    }

    /// <summary>Random and long, so a fast hash is enough.</summary>
    public static (string Text, StoredSecret Stored) NewSecret(DateTimeOffset now, int months)
    {
        var text = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        return (text, new StoredSecret(Guid.NewGuid().ToString("N"), Hash(text), now, now.AddMonths(months)));
    }

    private static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}

internal sealed record StoredSecret(string Id, string Hash, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);
