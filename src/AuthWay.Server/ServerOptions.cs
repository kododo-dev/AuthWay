using Kododo.AuthWay.Authorization;

namespace Kododo.AuthWay.Server;

/// <summary>How an API learns the permissions of a user.</summary>
public enum PermissionMode
{
    /// <summary>The API asks the server, and remembers the answer for a short time.</summary>
    Server,

    /// <summary>They are in the token, so a change applies when the token expires.</summary>
    Token,

    /// <summary>The API decides itself.</summary>
    None,
}

/// <summary>An API that accepts tokens of the server.</summary>
public sealed class ServerApi
{
    private TimeSpan? _accessTokenLifetime;

    internal ServerApi(string name)
    {
        Name = name;
        Scopes = [name];
    }

    /// <summary>The audience of its tokens.</summary>
    public string Name { get; }

    /// <summary>The scopes an application asks for to use it. Default: one, the name of the API.</summary>
    public IList<string> Scopes { get; set; }

    /// <summary>The name users see. Default: the name.</summary>
    public string? Title { get; set; }

    /// <summary>What a scope allows, as users read it when they are asked, e.g. "Reads your orders".</summary>
    public IDictionary<string, string> Descriptions { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The permissions it may know, e.g. <c>orders</c> for <c>orders</c> and everything that begins with
    /// <c>orders.</c>. Default: none.
    /// </summary>
    public IList<string> Permissions { get; set; } = [];

    /// <summary>How it learns the permissions. Default: as <see cref="ServerOptions.Permissions"/> says.</summary>
    public PermissionMode? PermissionMode { get; set; }

    /// <summary>Default: <see cref="ServerOptions.AccessTokenLifetime"/>.</summary>
    public TimeSpan? AccessTokenLifetime
    {
        get => _accessTokenLifetime;
        set
        {
            if (value is { } lifetime)
                ServerOptions.CheckAccess(lifetime);
            _accessTokenLifetime = value;
        }
    }

    internal bool Knows(string permission) => Permissions.Any(p =>
        PermissionNames.Comparer.Equals(p, permission) || permission.StartsWith(p + ".", StringComparison.OrdinalIgnoreCase));
}

/// <summary>An application whose users sign in at the server, or which calls APIs itself.</summary>
public sealed class ServerClient
{
    internal ServerClient(string id) => Id = id;

    /// <summary>The client id.</summary>
    public string Id { get; }

    /// <summary>The name users see. Default: the id.</summary>
    public string? Name { get; set; }

    /// <summary>At least 32 characters. Without one it is an application that cannot keep a secret, e.g. in a browser.</summary>
    public string? Secret { get; set; }

    /// <summary>Where users come back after signing in. Without any, users cannot sign in to it.</summary>
    public IList<string> RedirectUris { get; set; } = [];

    /// <summary>Where users may come back after signing out.</summary>
    public IList<string> PostLogoutRedirectUris { get; set; } = [];

    /// <summary>
    /// Where the server tells it that a user signed out, e.g. <c>https://shop.example.com/signout</c>; it has to support
    /// OpenID Connect Back-Channel Logout. Default: none.
    /// </summary>
    public string? BackChannelLogoutUri { get; set; }

    /// <summary>
    /// The scopes it may ask for, besides <c>openid</c>: <c>profile</c>, <c>email</c>, <c>roles</c> and those of APIs.
    /// Default: <c>profile</c> and <c>email</c>.
    /// </summary>
    public IList<string> Scopes { get; set; } = ["profile", "email"];

    /// <summary>It may stay signed in, with the scope <c>offline_access</c>. Default: <c>false</c>.</summary>
    public bool AllowRefreshTokens { get; set; }

    /// <summary>
    /// Asks users for consent, once for each scope. For applications of others. Needs the account pages. Default:
    /// <c>false</c>, so it is trusted.
    /// </summary>
    public bool RequireConsent { get; set; }

    /// <summary>
    /// It has to use PKCE. Only turn it off for an application with a secret that does not know PKCE; it then has to check
    /// the <c>nonce</c>. Default: <c>true</c>.
    /// </summary>
    public bool RequirePkce { get; set; } = true;

    /// <summary>It may call APIs on its own, without a user. Needs a secret. Default: <c>false</c>.</summary>
    public bool AllowClientCredentials { get; set; }

    /// <summary>
    /// The roles of the application when it calls APIs on its own: it has their permissions, as a user with these roles
    /// would. Not a role with all permissions. Default: none, so it has no permissions.
    /// </summary>
    public IList<string> Roles { get; set; } = [];
}

/// <summary>Settings of the OpenID Connect server.</summary>
public sealed class ServerOptions
{
    private static readonly TimeSpan MaxAccess = TimeSpan.FromDays(1);

    private TimeSpan _accessTokenLifetime = TimeSpan.FromMinutes(5);
    private TimeSpan _refreshTokenLifetime = TimeSpan.FromDays(14);
    private TimeSpan _keyLifetime = TimeSpan.FromDays(90);

    /// <summary>The address of the application, e.g. <c>https://login.example.com</c>; written in every token. Required.</summary>
    public string? Issuer { get; set; }

    /// <summary>The path of the endpoints. Default: <c>/connect</c>.</summary>
    public string Path { get; set; } = "/connect";

    /// <summary>Accepts requests without HTTPS. Only for development. Default: <c>false</c>.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>
    /// Who tells other applications that users signed out, e.g. with a proxy. Default: one that follows no redirects.
    /// </summary>
    public HttpMessageHandler? BackchannelHttpHandler { get; set; }

    /// <summary>How APIs learn the permissions of users. Default: <see cref="PermissionMode.Server"/>.</summary>
    public PermissionMode Permissions { get; set; } = PermissionMode.Server;

    /// <summary>Up to a day. Default: 5 minutes.</summary>
    public TimeSpan AccessTokenLifetime
    {
        get => _accessTokenLifetime;
        set
        {
            CheckAccess(value);
            _accessTokenLifetime = value;
        }
    }

    /// <summary>How long an application stays signed in without being used. Default: 14 days.</summary>
    public TimeSpan RefreshTokenLifetime
    {
        get => _refreshTokenLifetime;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            _refreshTokenLifetime = value;
        }
    }

    /// <summary>How long a key is used before the next one, at least a week. Default: 90 days.</summary>
    public TimeSpan KeyLifetime
    {
        get => _keyLifetime;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.FromDays(7));
            _keyLifetime = value;
        }
    }

    internal List<ServerApi> Apis { get; } = [];

    private volatile IReadOnlyList<ServerApi>? _current;

    /// <summary>With those of the panel.</summary>
    internal IReadOnlyList<ServerApi> Current
    {
        get => _current ?? Apis;
        set => _current = value;
    }

    internal List<ServerClient> Clients { get; } = [];

    /// <summary>Adds an API.</summary>
    /// <param name="name">Its name, the audience of its tokens.</param>
    /// <param name="configure">Configures it.</param>
    /// <returns>The same options.</returns>
    public ServerOptions AddApi(string name, Action<ServerApi>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var api = new ServerApi(name);
        configure?.Invoke(api);
        Apis.Add(api);
        return this;
    }

    /// <summary>
    /// Adds an application. One that is no longer added is deleted with its tokens a day after an instance first starts
    /// without it.
    /// </summary>
    /// <param name="id">Its client id.</param>
    /// <param name="configure">Configures it.</param>
    /// <returns>The same options.</returns>
    public ServerOptions AddClient(string id, Action<ServerClient> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(configure);
        var client = new ServerClient(id);
        configure(client);
        Clients.Add(client);
        return this;
    }

    internal static void CheckAccess(TimeSpan value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero, "AccessTokenLifetime");
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxAccess, "AccessTokenLifetime");
    }

    /// <summary>The longest time anything signed or encrypted with a key is accepted.</summary>
    internal TimeSpan LongestToken => _refreshTokenLifetime > MaxAccess ? _refreshTokenLifetime : MaxAccess;

    internal PermissionMode ModeOf(ServerApi? api) => api is null ? PermissionMode.None : api.PermissionMode ?? Permissions;

    internal ServerApi? ApiOf(string scope) => Current.FirstOrDefault(a => a.Scopes.Contains(scope));

    /// <summary>A client, or the issuer, has the name: an API with it would get tokens with that audience.</summary>
    internal bool IsTaken(string name) =>
        Clients.Any(c => c.Id.Equals(name, StringComparison.OrdinalIgnoreCase))
        || Issuer is { } issuer && issuer.TrimEnd('/').Equals(name.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    internal void Validate()
    {
        if (!Uri.TryCreate(Issuer, UriKind.Absolute, out var issuer) || issuer.Query.Length > 0 || issuer.Fragment.Length > 0
            || !(issuer.Scheme == Uri.UriSchemeHttps || AllowHttp && issuer.Scheme == Uri.UriSchemeHttp))
            throw Invalid("AuthWay's server needs Issuer, the https address of the application.");
        if (Path.Trim('/').Length == 0)
            throw Invalid("AuthWay's server needs a path of its own.");
        Path = "/" + Path.Trim('/');

        Unique(Apis.Select(a => a.Name), "API");
        Unique(Clients.Select(c => c.Id), "client");
        Unique(Apis.SelectMany(a => a.Scopes).Concat(StandardScopes), "scope");
        foreach (var api in Apis)
        {
            // An access token for it must not pass for an ID token of the client, or for something of the server.
            if (IsTaken(api.Name))
                throw Invalid($"The API {api.Name} has the name of a client or of the server itself.");
            if (api.Scopes.Count == 0 || api.Scopes.Any(s => s.Length == 0 || s.Any(char.IsWhiteSpace)))
                throw Invalid($"The API {api.Name} needs scopes, without spaces.");
            foreach (var permission in api.Permissions)
                PermissionNames.Validate(permission);
        }

        foreach (var client in Clients)
        {
            if (client.Secret is { Length: < 32 })
                throw Invalid($"The secret of the client {client.Id} needs at least 32 characters.");
            if (client.AllowClientCredentials && client.Secret is null)
                throw Invalid($"The client {client.Id} needs a secret to call APIs on its own.");
            if (client.RedirectUris.Count == 0 && !client.AllowClientCredentials)
                throw Invalid($"The client {client.Id} needs a redirect URI.");
            foreach (var uri in client.RedirectUris.Concat(client.PostLogoutRedirectUris))
                CheckRedirect(client, uri);
            if (!client.RequirePkce && client.Secret is null)
                throw Invalid($"The client {client.Id} has no secret, so it has to use PKCE.");
            if (client.BackChannelLogoutUri is { } logout && !IsLogoutUri(logout))
                throw Invalid($"The client {client.Id} cannot use the logout URI {logout}.");
            if (client.Roles.Count > 0 && !client.AllowClientCredentials)
                throw Invalid($"The client {client.Id} has roles, which only an application that calls APIs on its own can have.");
            if (client.Scopes.FirstOrDefault(s => !StandardScopes.Contains(s) && ApiOf(s) is null) is { } unknown)
                throw Invalid($"The client {client.Id} has the scope {unknown}, which no API has.");
        }
    }

    private static readonly string[] StandardScopes = ["openid", "profile", "email", "roles", "offline_access"];

    /// <summary>A code must not be sent unencrypted, or run as a script.</summary>
    private void CheckRedirect(ServerClient client, string text)
    {
        if (!IsRedirect(text))
            throw Invalid($"The client {client.Id} cannot use the redirect URI {text}.");
    }

    /// <summary>The server itself calls it.</summary>
    internal bool IsLogoutUri(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && AllowHttp);

    internal bool IsRedirect(string text) =>
        !(!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Fragment.Length > 0 || text.Contains('*')
            || uri.Scheme is "javascript" or "data" or "file" or "vbscript" or "blob" or "about"
            || uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback && !AllowHttp);

    private static void Unique(IEnumerable<string> names, string what)
    {
        if (names.GroupBy(n => n, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw Invalid($"The {what} {twice.Key} is defined twice.");
    }

    private static InvalidOperationException Invalid(string text) => new(text);
}
