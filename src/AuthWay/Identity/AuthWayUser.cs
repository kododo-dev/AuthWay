using Microsoft.AspNetCore.Identity;

namespace Kododo.AuthWay.Identity;

/// <summary>
/// The user of an application whose users AuthWay keeps itself (<c>AddAuthWay</c> without types). Use it with
/// <c>UserManager&lt;AuthWayUser&gt;</c> and <c>SignInManager&lt;AuthWayUser&gt;</c>.
/// </summary>
public class AuthWayUser : IdentityUser<Guid>
{
    /// <summary>A new user with a new id.</summary>
    public AuthWayUser() => Id = Guid.CreateVersion7();
}

/// <summary>The role of an application whose users AuthWay keeps itself.</summary>
public class AuthWayRole : IdentityRole<Guid>
{
    /// <summary>A new role with a new id.</summary>
    public AuthWayRole() => Id = Guid.CreateVersion7();
}
