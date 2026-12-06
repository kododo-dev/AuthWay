namespace Kododo.AuthWay.Identity;

/// <summary>The applications users sign in to with their accounts here; registered only with the server.</summary>
internal interface IConnectedApps
{
    /// <summary>Those the user gave consent to, or is signed in to.</summary>
    Task<IReadOnlyList<ConnectedApp>> GetAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Ends the consent and the tokens of an application.</summary>
    /// <returns><c>false</c> when there were none.</returns>
    Task<bool> RevokeAsync(string userId, string? userName, string appId, CancellationToken cancellationToken = default);

    /// <summary>Deletes what is kept about a deleted user.</summary>
    Task RemoveUserAsync(string userId);

    /// <summary>What an application asks for; <c>null</c> when the question is not valid any more.</summary>
    ConsentQuestion? FindQuestion(string? ticket);

    /// <returns>Where to go with the answer.</returns>
    Task<string> AnswerAsync(ConsentQuestion question, string? userName, bool allow, CancellationToken cancellationToken = default);

    /// <summary>Scopes as users see them, without those that say nothing to them.</summary>
    IReadOnlyList<AppScope> Describe(IEnumerable<string> scopes);
}

/// <param name="Id">The id of the application in the database.</param>
/// <param name="Scopes">What it may do.</param>
/// <param name="AllowedAt">When the user gave consent; <c>null</c> for a trusted application.</param>
/// <param name="LastUsedAt">When it last got a token, as far as it is known.</param>
internal sealed record ConnectedApp(
    string Id, string Name, IReadOnlyList<AppScope> Scopes, DateTimeOffset? AllowedAt, DateTimeOffset? LastUsedAt);

/// <param name="Api">The title of the API it is for.</param>
/// <param name="Description">What it allows, in the words of the developer.</param>
internal sealed record AppScope(string Name, string? Api, string? Description);

/// <param name="UserId">Who is asked.</param>
/// <param name="AppId">The id of the application in the database.</param>
/// <param name="Host">Where the user goes back to.</param>
/// <param name="Scopes">What it asks for.</param>
/// <param name="ReturnUrl">The request of the application.</param>
internal sealed record ConsentQuestion(
    string UserId, string AppId, string AppName, string? Host, string[] Scopes, string ReturnUrl);
