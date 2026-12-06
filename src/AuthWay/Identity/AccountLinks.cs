namespace Kododo.AuthWay.Identity;

/// <summary>Links to the account pages for the panel; registered only with the account pages.</summary>
internal interface IAccountLinks
{
    bool CanSend { get; }

    /// <summary>A link with which the user sets a password; for the administrator to hand over.</summary>
    Task<string> CreatePasswordLinkAsync(string userId);

    Task SendPasswordLinkAsync(string userId);

    Task SendConfirmationAsync(string userId);

    /// <summary>Whether the application can send emails with any text.</summary>
    bool CanNotify { get; }

    Task NotifyImpersonationAsync(string userId, string? actorName, DateTimeOffset endsAt);
}
