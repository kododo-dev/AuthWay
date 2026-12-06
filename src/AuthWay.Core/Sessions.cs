namespace Kododo.AuthWay;

/// <summary>
/// The sessions of users, when AuthWay keeps them on the server (<c>AddSessions</c>). Without that there are none.
/// </summary>
public interface IUserSessions
{
    /// <summary>The sessions of the user that have not expired, the last used first.</summary>
    Task<IReadOnlyList<UserSession>> GetAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Ends a session of the user at once; <c>false</c> when the user has no such session.</summary>
    Task<bool> RevokeAsync(string userId, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Ends the sessions of the user at once, and says how many there were.</summary>
    /// <param name="userId">The id of the user.</param>
    /// <param name="exceptCurrent">Keeps the session of the current request.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    Task<int> RevokeAllAsync(string userId, bool exceptCurrent = false, CancellationToken cancellationToken = default);
}

/// <summary>A signed-in browser of a user.</summary>
/// <param name="Id">The id of the session; not the secret in the cookie.</param>
/// <param name="CreatedAt">When the user signed in, in UTC.</param>
/// <param name="LastSeenAt">The last request, in UTC, to within a minute.</param>
/// <param name="ExpiresAt">When the session ends, in UTC, unless it is renewed.</param>
/// <param name="IpAddress">The address of the last request.</param>
/// <param name="UserAgent">What the browser said it is when the user signed in.</param>
/// <param name="IsCurrent">The session of the current request.</param>
public sealed record UserSession(
    Guid Id,
    DateTime CreatedAt,
    DateTime LastSeenAt,
    DateTime ExpiresAt,
    string? IpAddress,
    string? UserAgent,
    bool IsCurrent);
