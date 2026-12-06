# AuthWay

[![CI](https://github.com/kododo-dev/AuthWay/actions/workflows/ci.yml/badge.svg)](https://github.com/kododo-dev/AuthWay/actions/workflows/ci.yml)

User management for ASP.NET Core on top of ASP.NET Core Identity. AuthWay plugs into an existing application, like the other Way libraries, and adds what Identity does not have: permissions defined in code, groups of users in a tree, server-side sessions, a security event log, an admin panel in Way.Shell and account pages for end users. An optional OpenID Connect server, built on OpenIddict, lets other applications sign in with the same accounts.

> Early development. Done so far: both ways of plugging into Identity, permissions, groups, sessions, security events, account pages, the admin panel, the OpenID Connect server and its client. The plan is in [docs/plan.md](docs/plan.md) (in Polish).

## Packages

| Package | Contents |
|---|---|
| `Kododo.AuthWay.Core` | abstractions: permissions, groups, sessions, security events |
| `Kododo.AuthWay` | registration, Identity integration, permissions, sessions, event log |
| `Kododo.AuthWay.UI` | admin panel in Way.Shell |
| `Kododo.AuthWay.Account` | account pages for end users |
| `Kododo.AuthWay.PostgreSQL` | AuthWay tables and migrations for PostgreSQL |
| `Kododo.AuthWay.SqlServer` | AuthWay tables and migrations for SQL Server |
| `Kododo.AuthWay.Server` | OpenID Connect server |
| `Kododo.AuthWay.Client` | signing in and permissions for other applications that use the server |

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

### Permissions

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

AuthWay notes in Identity's cookie which roles of the role store it holds, when the user signs in and each time Identity reads the user again (`SecurityStampValidatorOptions.ValidationInterval`, 30 minutes by default). A handler of the application in `SecurityStampValidatorOptions.OnRefreshingPrincipal` keeps working: AuthWay notes the roles after it. A cookie made before AuthWay noted them works with the names of roles deleted or renamed, which AuthWay keeps only in the memory of the instance that made the change. On other instances, and after a restart, such a role keeps working in that cookie until Identity refreshes it. Shorten that time with `builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(5))`, at the cost of reading the user from the database more often.

Only identities created by ASP.NET Core Identity have permissions. For JWT bearer tokens the application issues to its users, add their authentication type: `x.Options.AuthenticationTypes.Add("AuthenticationTypes.Federation")`.

### Groups

Groups form a tree. Members of a group have its roles and the roles of every group above it. The roles also become role claims, so `[Authorize(Roles = "...")]` and `User.IsInRole` know them. In Identity's cookie a role taken away, deleted or renamed in the panel ends at once on the same instance, and on other instances after `AccessCacheDuration`; a role given since is added. A role that the application's own claims factory or `OnRefreshingPrincipal` left out of the cookie stays out. A cookie made before this version of AuthWay loses at once only the roles deleted or renamed on the same instance; a role taken away from the user ends there when Identity refreshes the cookie with the security stamp (`SecurityStampValidatorOptions.ValidationInterval`). AuthWay takes away only the roles Identity put into the cookie from the user's roles in the role store, so role claims the application adds itself stay, also with the name of a role in the store: claims of the user (`AspNetUserClaims`), its own `IClaimsTransformation` or claims factory. Identities of other authentication types, such as JWT bearer tokens added to `AuthenticationTypes`, get only the roles of the groups and keep their own roles as they are. The page of a user in the panel shows which role, and which group, each permission comes from.

```csharp
app.UseAuthWayGroups(); // the page of the administrators of groups, at /my-groups
```

A member of a group can be made its administrator in the panel. Group administrators add, move and remove members of their group and the groups below it, on a page of their own and without the rest of the panel. They add people by the whole user name or confirmed email. They do not change their own membership, that of anyone who administers a group, also one above theirs, or groups whose roles give every permission, the panel's `EditPermission`, a permission or a role the panel requires (`RequirePermission`, `RequireRole` or a policy), or `ImpersonationPermission`; the same holds for the groups below these. Whoever they add gets the roles of the group, so make someone an administrator only of a group whose roles they may give away. Before a change they confirm who they are, as in the panel.

An application with its own `IClaimsTransformation` registers it before `AddAuthWay`.

### Sessions

```csharp
x.AddSessions();
```

Keeps the sessions of Identity's application cookie in the database. The panel shows the sessions of a user with the device, the address and the time, and ends one of them or all at once. Locking or deleting a user, and changing or resetting a password, ends sessions too; after a password change the current one stays. The application does the same with `IUserSessions`.

Each signed-in request reads its session from the database. The database holds only a hash of the key in the cookie, and the tickets are protected with Data Protection, so several instances of the application must share its keys. Users who are signed in when `AddSessions` is turned on have to sign in again.

### Acting as another user

```csharp
x.Options.ImpersonationPermission = "users.impersonate";
```

Whoever has the permission can enter a user's account from the panel, to see the application as the user does. It needs the account pages and Identity's cookie, asks for a reason, and ends after 30 minutes or when the administrator is locked, signed out everywhere or loses the permission. Nobody enters the account of a user with permissions or roles they do not have, also roles from groups, unless they have every permission.

The start, the end and every request that is not a GET are recorded with the name of the administrator. The user gets an email when the application registers `Microsoft.AspNetCore.Identity.UI.Services.IEmailSender`. The account pages show only the overview. Add the bar with the time left to the application's own pages:

```html
<script src="/account/impersonation.js" defer></script>
```

`HttpContext.GetImpersonation()` tells the application about it, so that it can refuse what only the user may do, e.g. payments.

### Access to the panel

Before an important change, e.g. of roles, the panel asks for the password or a passkey, and not again for 10 minutes (`Options.ReauthenticationTime`). Users with neither, and an anonymous panel, are not asked. On the account pages, a user without a password who signed in longer ago than that is asked to sign in again before changing the email, two-factor authentication, passkeys or external logins, setting a password or deleting the account. Zero turns off asking in the panel, but not on the account pages: there a user without a password then has to have signed in within 10 minutes.

```csharp
x.AddUiEditor(o => o.EditPermission = "users.edit");
```

Those let into the panel without this permission only look.

The page Login settings changes registration, the rules for passwords and locks, passkeys and external logins while the application runs. What was changed there comes before the code and is kept in the database; other instances follow within a minute. Turn the page off with `o.LoginSettings = false`.

### Security events

Signing in and out, failed attempts, lockouts, changes of accounts and everything done in the panel are recorded in the database, with who did it. The panel shows them for the whole application and for one user. The application adds its own with `ISecurityEvents`. Events also go to `ILogger` and to the counter `authway.security_events` of the meter `Kododo.AuthWay`.

Events are kept for 90 days (`x.Options.SecurityEventRetention`). Addresses and browsers are personal data; `x.Options.RecordClientDetails = false` leaves them out. Behind a proxy the application needs `UseForwardedHeaders` to see the real address.

Failed sign-ins and changes of accounts are recorded by subclasses of `UserManager` and `SignInManager`, so register Identity before `AddAuthWay`. An application with managers of its own gets a warning at startup and records these events itself.

### Account pages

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

Emails with links to an address anybody may type in are limited: at most 3 to one address, and at most 10 asked for from one IP address, or by one user who changes the email, within 15 minutes (`o.EmailsPerAddress`, `o.RequestsPerClient`, `o.LimitWindow`). IPv6 addresses count by their /64 network. Over the limit, "Forgot password" and "Resend confirmation" answer as always and send nothing, registration creates the account without the email, which the user can ask for again later, and a change of the email asks to try again later. Registration itself asks to try again later only when the IP address has used up its limit; a password the rules refuse does not count. At most 4 such emails are sent at a time. Behind a proxy the application needs `UseForwardedHeaders`, or every request comes from the proxy and all share one limit.

Emails go through the application's `IEmailSender<TUser>`, with its own texts, or through `Microsoft.AspNetCore.Identity.UI.Services.IEmailSender`, with AuthWay's texts and look. Without either the pages leave out what needs email. Links in emails use `PublicUrl`. Without it they use the host of the request, but only in Development or when `AllowedHosts` lists the hosts of the application and the host filtering of ASP.NET Core runs, as with `WebApplication.CreateBuilder` and `CreateSlimBuilder`. With `CreateEmptyBuilder` set `PublicUrl`: `AddHostFiltering` alone filters nothing until `UseHostFiltering`, and AuthWay cannot see the middleware. Otherwise the pages send no emails with links and the application writes a warning to its log when it starts. Behind a proxy that sets the host from `X-Forwarded-Host`, set `PublicUrl`, or `ForwardedHeadersOptions.AllowedHosts`: `UseForwardedHeaders` replaces the host after the host filtering checked it. Before each email AuthWay also checks that the host of the request is one of `AllowedHosts`; when it is not, e.g. from `X-Forwarded-Host` with options given straight to `UseForwardedHeaders`, the email is not sent and a warning goes to the log. When accounts need a confirmed address (`RequireConfirmedAccount` or `RequireConfirmedEmail`), registration is offered only while the pages can send the email with the link.

With the second sender AuthWay also writes to users with a confirmed address about a sign-in from a new device and about every change of the password, email, passkeys, external logins and second factor. A browser is known by a cookie, until the password or the second factor changes. After AuthWay is added to an application with users, each of them gets one such email. With `PublicUrl` the emails have the button "This was not me": after a confirmation it signs the user out everywhere and sends a link to set a new password. When the email address has changed since, it locks the account and an administrator decides whose it is. Turn these emails off with `o.SecurityEmails = false`.

While nobody has the role in `FirstAdminRole`, the application writes a link to its log when it starts. Whoever opens it creates the first administrator. It works once, until the application stops.

`RequireTwoFactorFor` applies when these pages sign a user in with a password or an external login. Sign-ins made by the application's own code are not checked. The second factor is an authenticator app or a recovery code; codes by email or SMS are not supported.

Passkeys need the database schema version 3 of Identity (`o.Stores.SchemaVersion = IdentitySchemaVersions.Version3`) and its migration. The pages hide them otherwise.

The texts are in English and Polish, by the request's UI culture. An `IStringLocalizer` of the application, e.g. CultureWay, can change them; the key is the English text.

In the panel an administrator can send a user a link to set a password, create one to hand over, send a confirmation email, and turn two-factor authentication off when a phone is lost.

### Access to the other Ways

```csharp
app.UseWayShell("/admin").RequireAuthorization();
app.UseAuthWay().RequirePermission("authway");
app.UseConfigWay().RequirePermission("configway");
```

The panel at `/admin` lists only the Ways the user has the permission for. Whoever may open the AuthWay panel can give themselves any role, so treat its permission as full administration.

Groups and permissions need a storage package, and permissions also need roles in Identity.

## Development

```bash
cd src/AuthWay.UI/SPA
npm install
npm run build          # the panel embedded by AuthWay.UI

cd ../..
dotnet run --project AuthWay.Demo.Web   # http://localhost:5093, PostgreSQL from appsettings.json
dotnet test AuthWay.Tests
```

To work on AuthWay.UI and Way.Shell at once, build with `-p:UseLocalWayShell=true` and the WayShell repository checked out next to this one.

`npm run dev` in `src/AuthWay.UI/SPA` serves the panel with hot reload and sends the API to the running demo. `node src/AuthWay.Demo.Web/e2e/check.mjs http://localhost:5093` runs the browser scenarios against the demo (needs `npm i --no-save playwright` there).

AuthWay's own tables have hand-written migrations, generic over the type of the user's key. The Identity tables kept by AuthWay have ordinary ones: `dotnet ef migrations add <Name> --project AuthWay.PostgreSQL --startup-project AuthWay.PostgreSQL --context AuthWayIdentityDbContext --output-dir Migrations/Identity --framework net10.0`, and the same for `AuthWay.SqlServer`.

## Server

`Kododo.AuthWay.Server` makes the application an OpenID Connect server: users sign in to other applications with one account, and APIs accept its tokens. Built on [OpenIddict](https://github.com/openiddict/openiddict-core).

```csharp
builder.AddAuthWay<AppUser, Guid>(x =>
{
    x.UsePostgreSql(connectionString);
    x.AddAccountPages();
    x.AddServer(s =>
    {
        s.Issuer = "https://login.example.com";
        s.AddApi("orders", a => a.Permissions = ["orders"]);
        s.AddClient("shop", c =>
        {
            c.Name = "Shop";
            c.Secret = builder.Configuration["Shop:Secret"];
            c.RedirectUris = ["https://shop.example.com/signin-oidc"];
            c.PostLogoutRedirectUris = ["https://shop.example.com/signout-callback-oidc"];
            c.Scopes = ["profile", "email", "roles", "orders"];
            c.AllowRefreshTokens = true;
        });
    });
});

app.MapAuthWayAccount();
app.MapAuthWayServer();
```

Supported are the authorization code flow with PKCE (S256), refresh tokens and client credentials. A refresh token holds only while the session in which the user signed in lasts: it ends when the user signs out there, or an administrator or the user ends that session. A session that only expires, e.g. a cookie not used for long, ends nothing: the refresh token keeps working while the application uses it within `RefreshTokenLifetime` (14 days by default). A client without a secret is for browsers and mobile applications. A token is for one API at most. Every client has to use PKCE; set `RequirePkce = false` only for an application with a secret that does not know it.

### Consent

Set `RequireConsent` for applications of others. Users then see what the application asks for, and are asked again when it wants more. `Title` and `Descriptions` of an API are the words they read. Under "Applications with access" in their account they see every application they signed in to, and can take its access back. An access token already given to an API works there until it expires. Consent needs the account pages.

### In the panel

Administrators who may make changes add applications and APIs under "Connected applications", without a new deployment. An application can have several secrets at a time, each with an end, so that they can be replaced without a break. It can be turned off, also one from the code, and loses access at once; only APIs in the mode `Token` or `None`, which check tokens themselves, accept an access token already given until it expires. Everything else that is in the code is changed there, except how an API learns the permissions. `PanelOptions.Applications` hides the page. Other instances follow within a minute.

### Signing out of other applications

With `c.BackChannelLogoutUri`, or the address in the panel, the server tells an application when a session ends: the user signs out, an administrator signs them out or locks or deletes them, the password changes, or the application loses access. It sends a signed `logout_token` (OpenID Connect Back-Channel Logout) with the user (`sub`) and the session (`sid`, also in the ID token). The application checks it and ends its own session; `Kododo.AuthWay.Client` does, ASP.NET Core's OpenID Connect handler alone does not. The messages wait in the database and are tried five times within about 75 minutes. Then the event `app.logout_failed` is recorded. Sessions that only expire are not announced.

### Applications in the browser

Scripts of an application without a secret may call the server (CORS) from the sites of its redirect URIs. There is nothing to set. Every site may read the metadata and the keys; for tokens, user info, permissions and revocation the site has to be known. Cookies are never allowed. The APIs that such an application calls need a CORS policy of their own.

### Permissions in APIs

`Permissions` says how APIs learn the permissions of users, and `PermissionMode` of an API overrides it:

- `Server` (default): the API asks `/connect/permissions` with the token of the user. Access tokens last 5 minutes.
- `Token`: the permissions are in the token, so a change applies when the token expires.
- `None`: the API decides itself.

An API only learns the permissions it lists. The claim `authway_permissions` of the token says which mode it is.

### Programs without a user

An application that calls APIs on its own (client credentials) has the permissions of its roles, the same way as a user, so `RequirePermission` works for both. Give it the roles in the panel, on the page of the application, or in the code:

```csharp
s.AddClient("importer", c =>
{
    c.Secret = builder.Configuration["Importer:Secret"];
    c.Scopes = ["orders"];
    c.AllowClientCredentials = true;
    c.Roles = ["Importer"];
});
```

It cannot have a role with all permissions. Groups are for people, so an application is in none. When it is turned off, it loses its permissions at once.

Clients removed from the code are deleted a day after an instance first starts without them, so that an instance of an older version, started during a deployment, does not delete a client the new code added. Turn one off in the panel to stop it at once. Every instance saves the clients of its code again each hour.

### Keys

The keys are in the database, protected with data protection, and change every 90 days. Keep the data protection keys of the application outside of it, shared by all instances. Otherwise the server does not start after a new deployment.

Behind a proxy that ends HTTPS the application needs `UseForwardedHeaders`.

## Client

`Kododo.AuthWay.Client` connects other .NET applications to the server.

### Website

Register the application at the server with the addresses `/signin-oidc` (after signing in), `/signout-callback-oidc` (after signing out) and `/authway/backchannel` (told when a person signs out).

```csharp
builder.AddAuthWaySignIn(o =>
{
    o.Authority = "https://login.example.com";
    o.ClientId = "shop";
    o.ClientSecret = builder.Configuration["AuthWay:Secret"];
});

app.UseAuthentication();
app.UseAuthorization();
app.MapAuthWaySignIn();
```

Pages that require a user send visitors to the server; requests of scripts get 401. `GET /authway/login` and `POST /authway/logout` are for links and buttons. Signing out at the server ends the session here too. Which sessions ended is in `IDistributedCache`: with several instances register a shared one, such as Redis. Without it a restart forgets them. If the cache cannot be read, every request of a signed-in user gets 503, public pages included.

With `offline_access` in `Scopes` the access token is renewed, the name and the roles are read again, and a user who may no longer sign in is signed out, as is everybody when the application is turned off or loses its secret. `await HttpContext.GetTokenAsync("access_token")` gets the token for calling an API. Add the scope of one API to `Scopes` to use its permissions in the website; it needs `offline_access` too, and `AllowRefreshTokens` at the server, as the access token lives only minutes. While the token cannot be renewed, e.g. when the server is down, checking a permission ends with 503. After a renewal gets no answer, the next one is tried 15 seconds later, by one request.

### API

```csharp
builder.AddAuthWayApi(o =>
{
    o.Authority = "https://login.example.com";
    o.Name = "orders";
});

app.MapPost("/orders", CreateOrder).RequirePermission("orders.edit");
```

Tokens for other APIs are refused. `RequirePermission` and `IPermissionChecker` work in every mode of the server. When the API has to ask the server, it keeps the answer for `PermissionCacheTime` (10 seconds). If the server cannot be reached, the request ends with 503. Applications that sign in as themselves have the permissions of their roles.

Both can be used in one application. The server itself, with `AddAuthWay`, cannot be a client.

## License

MIT
