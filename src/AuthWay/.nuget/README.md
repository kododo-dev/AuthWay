# Kododo.AuthWay

User management for ASP.NET Core on top of ASP.NET Core Identity. AuthWay plugs into an existing application and adds what Identity does not have: permissions, groups, server-side sessions, a security event log and an admin panel.

> AuthWay is in early development.

## Install

```bash
dotnet add package Kododo.AuthWay
dotnet add package Kododo.AuthWay.UI
dotnet add package Kododo.AuthWay.PostgreSQL   # or Kododo.AuthWay.SqlServer
```

## Setup

An application with ASP.NET Core Identity of its own: AuthWay works with its `UserManager` and `RoleManager` and keeps only its own tables, in the `authway` schema.

```csharp
builder.Services.AddIdentityCore<AppUser>()
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<AppDbContext>();

builder.AddAuthWay<AppUser, Guid>(x =>
{
    x.UsePostgreSql(connectionString);
    x.AddUiEditor();
});

app.UseAuthWay().RequireAuthorization("Admin"); // the panel at /auth
```

`AddAuthWay<AppUser>()` is for users with the default `string` key, and `AddAuthWay<AppUser, AppRole, Guid>()` for an own role type.

An application without users yet: AuthWay keeps them itself, as `AuthWayUser` and `AuthWayRole` with `Guid` keys, with the Identity tables in the `authway` schema.

```csharp
builder.AddAuthWay(x =>
{
    x.UsePostgreSql(connectionString);
    x.AddUiEditor();
});
```

## Permissions

Permissions are defined in code and given to roles in the panel.

```csharp
public static class Permissions
{
    [PermissionGroup("Orders")]
    public static class Orders
    {
        [Permission("Edit orders")]
        public const string Edit = "orders.edit";
    }
}

builder.AddAuthWay<AppUser, Guid>(x =>
{
    x.AddPermissions(typeof(Permissions));
    x.GrantAllPermissionsTo("Admin");        // a role that always has every permission
    // ...
});

app.MapPost("/orders", CreateOrder).RequirePermission(Permissions.Orders.Edit);
```

`[RequirePermission("orders.edit")]` and `[Authorize(Policy = "perm:orders.edit")]` do the same on controllers, and `IPermissionChecker` checks in code. Permissions required on endpoints show up in the panel also without `AddPermissions`.

The permissions of a user are worked out on the server and kept in memory for a minute (`x.Options.AccessCacheDuration`). Changes made in the panel apply at once on the same instance of the application. Changes made on another instance apply after that time.

A role deleted or renamed in the panel may keep working, on other instances and after a restart, in a cookie made before this version of AuthWay until Identity refreshes it (`SecurityStampValidatorOptions.ValidationInterval`, 30 minutes by default). A handler of the application in `SecurityStampValidatorOptions.OnRefreshingPrincipal` keeps working: AuthWay notes the roles after it.

Only identities created by ASP.NET Core Identity have permissions. For JWT bearer tokens the application issues to its users, add their authentication type: `x.Options.AuthenticationTypes.Add("AuthenticationTypes.Federation")`.

## Groups

Groups form a tree. Members of a group have its roles and the roles of every group above it. The roles also become role claims, so `[Authorize(Roles = "...")]` and `User.IsInRole` know them. In Identity's cookie a role taken away, deleted or renamed in the panel ends at once on the same instance, and on other instances after `AccessCacheDuration`; a role given since is added. A role that the application's own claims factory or `OnRefreshingPrincipal` left out of the cookie stays out. A cookie made before this version of AuthWay loses at once only the roles deleted or renamed on the same instance; a role taken away from the user ends there when Identity refreshes the cookie with the security stamp (`SecurityStampValidatorOptions.ValidationInterval`). AuthWay takes away only the roles Identity put into the cookie from the user's roles in the role store, so role claims the application adds itself stay, also with the name of a role in the store: claims of the user (`AspNetUserClaims`), its own `IClaimsTransformation` or claims factory. Identities of other authentication types, such as JWT bearer tokens added to `AuthenticationTypes`, get only the roles of the groups and keep their own roles as they are. The page of a user in the panel shows which role, and which group, each permission comes from.

```csharp
app.UseAuthWayGroups(); // the page of the administrators of groups, at /my-groups
```

A member of a group can be made its administrator in the panel. Group administrators add, move and remove members of their group and the groups below it, on a page of their own and without the rest of the panel. They add people by the whole user name or confirmed email. They do not change their own membership, that of anyone who administers a group, also one above theirs, or groups whose roles give every permission, the panel's `EditPermission`, a permission or a role the panel requires (`RequirePermission`, `RequireRole` or a policy), or `ImpersonationPermission`; the same holds for the groups below these. Whoever they add gets the roles of the group, so make someone an administrator only of a group whose roles they may give away. Before a change they confirm who they are, as in the panel.

An application with its own `IClaimsTransformation` registers it before `AddAuthWay`.

## Sessions

```csharp
x.AddSessions();
```

Keeps the sessions of Identity's application cookie in the database. The panel shows the sessions of a user with the device, the address and the time, and ends one of them or all at once. Locking or deleting a user, and changing or resetting a password, ends sessions too; after a password change the current one stays. The application does the same with `IUserSessions`.

Each signed-in request reads its session from the database. The database holds only a hash of the key in the cookie, and the tickets are protected with Data Protection, so several instances of the application must share its keys. Users who are signed in when `AddSessions` is turned on have to sign in again.

## Security events

Signing in and out, failed attempts, lockouts, changes of accounts and everything done in the panel are recorded in the database, with who did it. The panel shows them for the whole application and for one user. The application adds its own with `ISecurityEvents`. Events also go to `ILogger` and to the counter `authway.security_events` of the meter `Kododo.AuthWay`.

Events are kept for 90 days (`x.Options.SecurityEventRetention`). Addresses and browsers are personal data; `x.Options.RecordClientDetails = false` leaves them out. Behind a proxy the application needs `UseForwardedHeaders` to see the real address.

Failed sign-ins and changes of accounts are recorded by subclasses of `UserManager` and `SignInManager`, so register Identity before `AddAuthWay`. An application with managers of its own gets a warning at startup and records these events itself.

## Account pages

`Kododo.AuthWay.Account` adds the pages users need: sign-in, registration, password reset, two-factor authentication, passkeys, external logins, and their own profile, sessions and data.

```csharp
builder.AddAuthWay<AppUser, Guid>(x =>
{
    x.AddAccountPages(o =>
    {
        o.Title = "My application";
        o.PublicUrl = "https://app.example.com";
        o.FirstAdminRole = "Admin";
        o.RequireTwoFactorFor("Admin");
        o.AllowRegistration = true;             // off by default
    });
    // ...
});

app.MapAuthWayAccount();
```

Identity needs its sign-in manager and cookies. The pages are at `/account`, and Identity's cookie redirects to them unless the application set its own paths. `LogoUrl` and `AccentColor` change the look. A public demo can show an account with its password on the sign-in page, with a button that fills them in: `o.DemoAccount = new("admin@example.com", "Demo-Passw0rd!")`. To replace a page, add a Razor Page at the same path, e.g. `Areas/AuthWay/Pages/Login.cshtml`.

Emails with links to an address anybody may type in are limited: at most 3 to one address, and at most 10 asked for from one IP address, or by one user who changes the email, within 15 minutes (`o.EmailsPerAddress`, `o.RequestsPerClient`, `o.LimitWindow`). Over the limit nothing is sent and the pages answer as always; registration asks to try again later only when the IP address has used up its limit. Behind a proxy the application needs `UseForwardedHeaders`.

Emails go through the application's `IEmailSender<TUser>`, with its own texts, or through `Microsoft.AspNetCore.Identity.UI.Services.IEmailSender`, with AuthWay's texts and look. Without either the pages leave out what needs email. Links in emails use `PublicUrl`; without it they use the host of the request, so set it, or `AllowedHosts` with the host filtering of `WebApplication.CreateBuilder` (`AddHostFiltering` alone is not enough), and with `X-Forwarded-Host` also `ForwardedHeadersOptions.AllowedHosts`. An email whose host is not one of `AllowedHosts` is not sent. When accounts need a confirmed address, registration is offered only while the pages can send the email with the link.

With the second sender AuthWay also writes to users with a confirmed address about a sign-in from a new device and about every change of the password, email, passkeys, external logins and second factor. A browser is known by a cookie, until the password or the second factor changes. After AuthWay is added to an application with users, each of them gets one such email. With `PublicUrl` the emails have the button "This was not me": after a confirmation it signs the user out everywhere and sends a link to set a new password. When the email address has changed since, it locks the account and an administrator decides whose it is. Turn these emails off with `o.SecurityEmails = false`.

While nobody has the role in `FirstAdminRole`, the application writes a link to its log when it starts. Whoever opens it creates the first administrator. It works once, until the application stops.

`RequireTwoFactorFor` applies when these pages sign a user in with a password or an external login. Sign-ins made by the application's own code are not checked. The second factor is an authenticator app or a recovery code; codes by email or SMS are not supported.

Passkeys need the database schema version 3 of Identity (`o.Stores.SchemaVersion = IdentitySchemaVersions.Version3`) and its migration. The pages hide them otherwise.

The texts are in English and Polish, by the request's UI culture. An `IStringLocalizer` of the application, e.g. CultureWay, can change them; the key is the English text.

In the panel an administrator can send a user a link to set a password, create one to hand over, send a confirmation email, and turn two-factor authentication off when a phone is lost.

## Access to the other Ways

```csharp
app.UseWayShell("/admin").RequireAuthorization();
app.UseAuthWay().RequirePermission("authway");
app.UseConfigWay().RequirePermission("configway");
```

The panel at `/admin` lists only the Ways the user has the permission for. Whoever may open the AuthWay panel can give themselves any role, so treat its permission as full administration.

Groups and permissions need a storage package, and permissions also need roles in Identity.

## Links

- Source: https://github.com/kododo-dev/AuthWay
