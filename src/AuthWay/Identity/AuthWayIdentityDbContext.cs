using Kododo.AuthWay.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Kododo.AuthWay.Identity;

/// <summary>
/// The Identity tables of an application whose users AuthWay keeps itself, in the <c>authway</c> schema next to
/// AuthWay's own tables. Its migrations are ordinary EF Core ones, generated in each storage package for Identity
/// schema version 3, with passkeys.
/// </summary>
/// <remarks>
/// Identity reads the schema version and the other store options from the application's services, not from the
/// context, so AuthWay enforces version 3 there (see <c>AddAuthWay</c>) and the design-time factories pass it too.
/// </remarks>
internal sealed class AuthWayIdentityDbContext(DbContextOptions<AuthWayIdentityDbContext> options)
    : IdentityDbContext<AuthWayUser, AuthWayRole, Guid>(options)
{
    public const string HistoryTable = "__IdentityMigrationsHistory";

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.HasDefaultSchema(AuthWayDbContext<int>.Schema);
        builder.Entity<AuthWayUser>().ToTable("Users");
        builder.Entity<AuthWayRole>().ToTable("Roles");
        builder.Entity<IdentityUserRole<Guid>>().ToTable("UserRoles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("UserClaims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("UserLogins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("UserTokens");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("RoleClaims");
        builder.Entity<IdentityUserPasskey<Guid>>().ToTable("UserPasskeys");
    }
}
