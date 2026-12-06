using Microsoft.AspNetCore.Http;

namespace Kododo.AuthWay.Identity;

/// <summary>Emails to users about their accounts; registered only with the account pages. Sent in the background.</summary>
internal interface IAccountNotices
{
    /// <summary>The user signed in with Identity's cookie, or it was refreshed.</summary>
    void SignedIn(HttpContext context, string userId, string? securityStamp, bool isNew);

    /// <summary>A security event that may be worth an email.</summary>
    void Happened(string type, string userId);

    /// <param name="oldEmail">The address before, which the user had confirmed.</param>
    void EmailChanged(string userId, string oldEmail);
}
