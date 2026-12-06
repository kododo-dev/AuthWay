# Kododo.AuthWay.Server

OpenID Connect server for AuthWay: users sign in to other applications with one account, and APIs accept its tokens. Built on [OpenIddict](https://github.com/openiddict/openiddict-core).

> AuthWay is in early development.

## Usage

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

## Consent

Set `RequireConsent` for applications of others. Users then see what the application asks for, and are asked again when it wants more. `Title` and `Descriptions` of an API are the words they read. Under "Applications with access" in their account they see every application they signed in to, and can take its access back. An access token already given to an API works there until it expires. Consent needs the account pages.

## In the panel

Administrators who may make changes add applications and APIs under "Connected applications", without a new deployment. An application can have several secrets at a time, each with an end, so that they can be replaced without a break. It can be turned off, also one from the code, and loses access at once; only APIs in the mode `Token` or `None`, which check tokens themselves, accept an access token already given until it expires. Everything else that is in the code is changed there, except how an API learns the permissions. `PanelOptions.Applications` hides the page. Other instances follow within a minute.

## Signing out of other applications

With `c.BackChannelLogoutUri`, or the address in the panel, the server tells an application when a session ends: the user signs out, an administrator signs them out or locks or deletes them, the password changes, or the application loses access. It sends a signed `logout_token` (OpenID Connect Back-Channel Logout) with the user (`sub`) and the session (`sid`, also in the ID token). The application checks it and ends its own session; `Kododo.AuthWay.Client` does, ASP.NET Core's OpenID Connect handler alone does not. The messages wait in the database and are tried five times within about 75 minutes. Then the event `app.logout_failed` is recorded. Sessions that only expire are not announced.

## Applications in the browser

Scripts of an application without a secret may call the server (CORS) from the sites of its redirect URIs. There is nothing to set. Every site may read the metadata and the keys; for tokens, user info, permissions and revocation the site has to be known. Cookies are never allowed. The APIs that such an application calls need a CORS policy of their own.

## Permissions in APIs

`Permissions` says how APIs learn the permissions of users, and `PermissionMode` of an API overrides it:

- `Server` (default): the API asks `/connect/permissions` with the token of the user. Access tokens last 5 minutes.
- `Token`: the permissions are in the token, so a change applies when the token expires.
- `None`: the API decides itself.

An API only learns the permissions it lists. The claim `authway_permissions` of the token says which mode it is.

Clients removed from the code are deleted a day after an instance first starts without them, so that an instance of an older version, started during a deployment, does not delete a client the new code added. Turn one off in the panel to stop it at once. Every instance saves the clients of its code again each hour.

## Keys

The keys are in the database, protected with data protection, and change every 90 days. Keep the data protection keys of the application outside of it, shared by all instances. Otherwise the server does not start after a new deployment.

Behind a proxy that ends HTTPS the application needs `UseForwardedHeaders`.

## Links

- Source: https://github.com/kododo-dev/AuthWay
