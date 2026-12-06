namespace Kododo.AuthWay.Client;

/// <summary>How to reach the AuthWay server.</summary>
public abstract class AuthWayClientOptions
{
    /// <summary>The address of the server, its <c>Issuer</c>, e.g. <c>https://login.example.com</c>.</summary>
    public string Authority { get; set; } = "";

    /// <summary>Allows a server without HTTPS; only for development. Default: <c>false</c>.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>
    /// How long the permissions from the server are used before it is asked again. Within one request it is asked once
    /// in any case. Default: 10 seconds.
    /// </summary>
    public TimeSpan PermissionCacheTime { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Who talks to the server, e.g. with a proxy. Default: the one of .NET.</summary>
    public HttpMessageHandler? BackchannelHttpHandler { get; set; }

    internal virtual void Validate()
    {
        if (!Uri.TryCreate(Authority, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps && !(AllowHttp && uri.Scheme == Uri.UriSchemeHttp))
            throw new InvalidOperationException("AuthWay: set Authority to the address of the server; it has to begin with https://.");
        if (PermissionCacheTime < TimeSpan.Zero)
            throw new InvalidOperationException("AuthWay: PermissionCacheTime cannot be negative.");
    }
}

/// <summary>An API that accepts the tokens of an AuthWay server.</summary>
public sealed class AuthWayApiOptions : AuthWayClientOptions
{
    /// <summary>The name of this API at the server, e.g. <c>orders</c>. Tokens for other APIs are refused.</summary>
    public string Name { get; set; } = "";

    internal override void Validate()
    {
        base.Validate();
        if (string.IsNullOrWhiteSpace(Name))
            throw new InvalidOperationException("AuthWay: set Name to the name of this API at the server.");
    }
}

/// <summary>A website whose users sign in at an AuthWay server.</summary>
public sealed class AuthWaySignInOptions : AuthWayClientOptions
{
    /// <summary>The id of this application at the server.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>The secret of this application; <c>null</c> when it has none.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>
    /// What it asks for besides <c>openid</c>, e.g. <c>roles</c> or the scope of an API. With <c>offline_access</c> the
    /// access token is renewed as long as the user is here; the scope of an API needs it, as the token lives only minutes.
    /// Default: <c>profile</c> and <c>email</c>.
    /// </summary>
    public IList<string> Scopes { get; set; } = ["profile", "email"];

    /// <summary>
    /// Where the endpoints of <c>MapAuthWaySignIn</c> are. The server calls <c>backchannel</c> below it when a user
    /// signs out. Default: <c>/authway</c>.
    /// </summary>
    public string Path { get; set; } = "/authway";

    /// <summary>How long a user who does nothing stays signed in. Default: 8 hours.</summary>
    public TimeSpan CookieLifetime { get; set; } = TimeSpan.FromHours(8);

    internal override void Validate()
    {
        base.Validate();
        if (string.IsNullOrWhiteSpace(ClientId))
            throw new InvalidOperationException("AuthWay: set ClientId to the id of this application at the server.");
        if (CookieLifetime <= TimeSpan.Zero)
            throw new InvalidOperationException("AuthWay: CookieLifetime has to be positive.");
        if (Path.Trim('/').Length == 0)
            throw new InvalidOperationException("AuthWay: Path cannot be empty.");
        Path = "/" + Path.Trim('/');
        if (Scopes.Any(s => !StandardScopes.Contains(s)) && !Scopes.Contains("offline_access"))
            throw new InvalidOperationException(
                "AuthWay: the scope of an API needs offline_access in Scopes, and refresh tokens allowed at the server. "
                + "The access token lives a few minutes; without renewing it the permissions would be gone or out of date.");
    }

    private static readonly HashSet<string> StandardScopes =
        new(StringComparer.Ordinal) { "openid", "profile", "email", "roles", "phone", "address", "offline_access" };
}
