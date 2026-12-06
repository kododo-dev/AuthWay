namespace Kododo.AuthWay.Settings;

/// <summary>What the panel sees and changes of the OpenID Connect server; registered only with the server.</summary>
internal interface IServerAdmin
{
    Task<IReadOnlyList<AppSummary>> GetAppsAsync(CancellationToken cancellationToken = default);

    Task<AppDetails> GetAppAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Those with a consent or a live token.</summary>
    Task<(IReadOnlyList<AppUser> Items, int Total)> GetAppUsersAsync(
        string id, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <returns>The id in the database, and the secret, which nobody sees again.</returns>
    Task<(string Id, string? Secret)> CreateAppAsync(NewApp app, CancellationToken cancellationToken = default);

    Task SaveAppAsync(string id, AppSettings settings, CancellationToken cancellationToken = default);

    Task SetAppEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default);

    Task DeleteAppAsync(string id, CancellationToken cancellationToken = default);

    Task<string> CreateSecretAsync(string id, int months, CancellationToken cancellationToken = default);

    Task DeleteSecretAsync(string id, string secretId, CancellationToken cancellationToken = default);

    Task RevokeUsersAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Of an application that calls APIs on its own and is not from the code.</summary>
    Task SetAppRolesAsync(string id, string[] roles, CancellationToken cancellationToken = default);

    Task<ApiList> GetApisAsync(CancellationToken cancellationToken = default);

    /// <summary>Of an API from the code, only the mode.</summary>
    Task SaveApiAsync(ApiSettings api, bool isNew, CancellationToken cancellationToken = default);

    Task DeleteApiAsync(string name, CancellationToken cancellationToken = default);

    Task<KeyList> GetKeysAsync(CancellationToken cancellationToken = default);

    Task CreateKeyAsync(CancellationToken cancellationToken = default);
}

/// <param name="Id">In the database.</param>
/// <param name="ClientId">What the application calls itself.</param>
/// <param name="Name">What users see.</param>
/// <param name="Kind"><c>web</c>, <c>public</c> or <c>machine</c>.</param>
/// <param name="FromCode">Then it is changed there.</param>
/// <param name="Disabled">Nobody can sign in to it.</param>
/// <param name="People">How many users have a consent or a live token.</param>
/// <param name="LastUsedAt">When it last got a token, as far as it is known.</param>
/// <param name="SecretExpiresAt">When the last of its secrets expires; <c>null</c> when there are none of the panel.</param>
/// <param name="Roles">Of an application that calls APIs on its own.</param>
internal sealed record AppSummary(
    string Id, string ClientId, string Name, string Kind, bool FromCode, bool Disabled, int People, DateTimeOffset? LastUsedAt,
    DateTimeOffset? SecretExpiresAt, string[] Roles);

/// <param name="ScopeChoices">What it may be given.</param>
/// <param name="CanAskConsent">With the account pages.</param>
internal sealed record AppDetails(
    AppSummary App, AppSettings Settings, IReadOnlyList<AppSecret> Secrets, IReadOnlyList<ScopeChoice> ScopeChoices, bool CanAskConsent);

internal sealed record AppSettings(
    string Name, string[] RedirectUris, string[] PostLogoutRedirectUris, string[] Scopes, bool AllowRefreshTokens, bool RequireConsent,
    string? BackChannelLogoutUri);

internal sealed record NewApp(string ClientId, string Name, string Kind, string? RedirectUri);

internal sealed record AppSecret(string Id, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <param name="Api">The title of its API; <c>null</c> for a standard one.</param>
internal sealed record ScopeChoice(string Name, string? Api, string? Description);

internal sealed record AppUser(string UserId, DateTimeOffset? AllowedAt, DateTimeOffset? LastUsedAt);

internal sealed record ApiList(IReadOnlyList<ScopeUse> Standard, IReadOnlyList<ApiInfo> Apis, string DefaultMode, int DefaultMinutes);

internal sealed record ScopeUse(string Name, string? Description, int Apps);

/// <param name="Mode">What the panel says; <c>null</c> as the code does.</param>
/// <param name="CodeMode">What applies when the panel says nothing.</param>
internal sealed record ApiInfo(
    string Name, string Title, bool FromCode, IReadOnlyList<ScopeUse> Scopes, IReadOnlyList<string> Permissions, string? Mode,
    string CodeMode, int? AccessTokenMinutes);

internal sealed record ApiSettings(
    string Name, string? Title, ApiScope[] Scopes, string[] Permissions, string? Mode, int? AccessTokenMinutes);

internal sealed record ApiScope(string Name, string? Description);

/// <param name="LifetimeDays">How often the key changes by itself.</param>
/// <param name="PublishDays">How long a new key waits before it is used.</param>
internal sealed record KeyList(IReadOnlyList<KeyInfo> Keys, int LifetimeDays, int PublishDays);

/// <param name="State"><c>next</c>, <c>used</c> or <c>old</c>.</param>
/// <param name="EndsAt">When the next one replaces it, or when an old one is deleted.</param>
internal sealed record KeyInfo(int Number, DateTimeOffset ActivatesAt, string State, DateTimeOffset? EndsAt);
