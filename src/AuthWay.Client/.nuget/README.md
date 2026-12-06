# Kododo.AuthWay.Client

Connects websites and APIs to an AuthWay server: signing in, signing out everywhere and permissions.

> AuthWay is in early development.

## Website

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

## API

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

## Links

- Source: https://github.com/kododo-dev/AuthWay
