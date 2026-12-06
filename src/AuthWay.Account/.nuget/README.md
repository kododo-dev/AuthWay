# Kododo.AuthWay.Account

Account pages for AuthWay, rendered on the server: sign-in, registration, password reset, two-factor authentication, passkeys, external logins, and the user's own profile, sessions and data.

> AuthWay is in early development.

## Usage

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

Changes that would let the thief of a session keep the account ask for the password. A user without a password who signed in longer ago than `Options.ReauthenticationTime` (10 minutes by default, and 10 minutes also when it is zero) is asked to sign in again before changing the email, two-factor authentication, passkeys or external logins, setting a password or deleting the account.

Passkeys need the database schema version 3 of Identity (`o.Stores.SchemaVersion = IdentitySchemaVersions.Version3`) and its migration. The pages hide them otherwise.

The texts are in English and Polish, by the request's UI culture. An `IStringLocalizer` of the application, e.g. CultureWay, can change them; the key is the English text.

In the panel an administrator can send a user a link to set a password, create one to hand over, send a confirmation email, and turn two-factor authentication off when a phone is lost.

## Links

- Source: https://github.com/kododo-dev/AuthWay
