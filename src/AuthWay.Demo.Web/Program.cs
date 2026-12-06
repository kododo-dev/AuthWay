using System.Security.Claims;
using System.Text.Encodings.Web;
using Kododo.AuthWay;
using Kododo.AuthWay.Account;
using Kododo.AuthWay.Demo.Web;
using Kododo.AuthWay.PostgreSQL;
using Kododo.AuthWay.Server;
using Kododo.AuthWay.UI;
using Kododo.Way.Shell;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("DemoDB")!;

// The application's own ASP.NET Core Identity, as an existing application has it.
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
builder.Services
    .AddIdentityCore<AppUser>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager();
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();

// AuthWay on top of it: the panel, and AuthWay's own tables in the authway schema.
builder.AddAuthWay<AppUser, Guid>(x =>
{
    x.UsePostgreSql(connectionString);
    x.AddPermissions(typeof(DemoPermissions));
    x.GrantAllPermissionsTo("Admin");
    x.Options.ImpersonationPermission = DemoPermissions.Users.Impersonate;
    x.AddSessions();
    x.AddAccountPages(o =>
    {
        o.Title = "AuthWay Demo";
        o.AllowRegistration = true;
        o.AllowDeletion = true;
        o.PublicUrl = builder.Configuration["PublicUrl"];
    });
    // Sign-in for other applications, when the demo knows its own address.
    if (builder.Configuration["PublicUrl"] is { } address && builder.Configuration["Sample:Secret"] is { } secret)
        x.AddServer(s =>
        {
            s.Issuer = address;
            s.AllowHttp = builder.Environment.IsDevelopment();
            s.AddApi("orders", a =>
            {
                a.Permissions = ["orders"];
                a.Descriptions["orders"] = "Reads and changes orders, as you may";
            });
            s.AddClient("sample", c =>
            {
                c.Name = "Sample application";
                c.Secret = secret;
                c.RedirectUris = ["http://localhost:5094/signin-oidc"];
                c.PostLogoutRedirectUris = ["http://localhost:5094/signout-callback-oidc"];
                c.BackChannelLogoutUri = "http://localhost:5094/authway/backchannel";
                c.Scopes = ["profile", "email", "roles", "orders"];
                c.AllowRefreshTokens = true;
                c.RequireConsent = true;
            });
            // A program without a user: it calls the orders API with the permissions of the role Editor.
            s.AddClient("importer", c =>
            {
                c.Name = "Order importer";
                c.Secret = secret;
                c.Scopes = ["orders"];
                c.AllowClientCredentials = true;
                c.Roles = ["Editor"];
            });
        });
    x.AddUiEditor();
});

// Emails go nowhere, only to the page /mail. Off in the public demo, where anyone could read them.
if (builder.Configuration.GetValue<bool>("Mailbox"))
{
    builder.Services.AddSingleton<DemoMailbox>();
    builder.Services.AddSingleton<IEmailSender>(p => p.GetRequiredService<DemoMailbox>());
}

builder.Services.AddWayShell(o =>
{
    o.Title = "AuthWay Demo";
    o.HomeUrl = "~/";
});

var app = builder.Build();

// The account pages and emails in the language of the browser.
app.UseRequestLocalization(o => o.SetDefaultCulture("en").AddSupportedCultures("en", "pl").AddSupportedUICultures("en", "pl"));

await DemoData.SeedAsync(app.Services);

app.MapGet("/", async (HttpContext context, UserManager<AppUser> users, IPermissionChecker checker) =>
{
    var root = context.Request.PathBase;
    var html = HtmlEncoder.Default;
    var names = await users.Users.OrderBy(u => u.UserName).Select(u => u.UserName!).Take(50).ToListAsync();
    var current = context.User.Identity?.Name;
    var permissions = await checker.GetPermissionsAsync(context.User);
    var roles = context.User.FindAll(ClaimTypes.Role).Select(c => c.Value);
    return Results.Content(
        $"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="UTF-8"/>
          <meta name="viewport" content="width=device-width,initial-scale=1"/>
          <title>AuthWay Demo</title>
          <script src="{root}/account/impersonation.js" defer></script>
        </head>
        <body style="font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',sans-serif;max-width:680px;margin:48px auto;padding:0 24px;color:#111827">
          <h1>AuthWay Demo</h1>
          <p>An application with its own ASP.NET Core Identity: users with fields of their own (first name, last name,
             department) and three roles. AuthWay adds permissions, groups, sessions, a log of security events,
             account pages and the admin panel on top of it, without
             touching the application's tables.</p>
          <p><a href="{root}/auth">Open the admin panel</a>, <a href="{root}/account">your account</a>, <a href="{root}/account/register">create an account</a></p>
          <h2>Try the permissions</h2>
          <form method="post" action="{root}/sign-in">
            <select name="user" aria-label="User">{string.Concat(names.Select(n => $"<option{(n == current ? " selected" : "")}>{html.Encode(n)}</option>"))}</select>
            <button>Sign in as this user</button>
          </form>
          <form method="post" action="{root}/sign-out">
            <p>Signed in: <b id="user">{html.Encode(current ?? "nobody")}</b> <button>Sign out</button></p>
          </form>
          <p>Roles, also from groups: <span id="roles">{html.Encode(string.Join(", ", roles))}</span></p>
          <p>Permissions: <span id="permissions">{html.Encode(string.Join(", ", permissions))}</span></p>
          <p><a href="{root}/orders">Orders</a>, <a href="{root}/invoices">invoices</a>: these pages require a permission.</p>
          <p style="color:#6b7280;font-size:.9rem">Anyone may change the data here; it is sample data.</p>
        </body>
        </html>
        """,
        "text/html");
});

// Only in a demo: signs in as any of the sample users, without a password.
app.MapPost("/sign-in", async (
    HttpContext context, [FromForm] string user, UserManager<AppUser> users, SignInManager<AppUser> signIn) =>
{
    if (await users.FindByNameAsync(user) is not { } found)
        return Results.NotFound();
    await signIn.SignInAsync(found, isPersistent: false);
    return Results.LocalRedirect($"{context.Request.PathBase}/");
}).DisableAntiforgery();

app.MapPost("/sign-out", async (HttpContext context, SignInManager<AppUser> signIn) =>
{
    await signIn.SignOutAsync();
    return Results.LocalRedirect($"{context.Request.PathBase}/");
});

if (app.Services.GetService<DemoMailbox>() is { } mailbox)
{
    app.MapGet("/mail", (HtmlEncoder html) => Results.Content(
        "<!doctype html><meta charset=utf-8><title>Mailbox</title><h1>Mailbox</h1><ul>" + string.Concat(mailbox.All.Select((m, i) =>
            $"<li><a href=\"mail/{i}\">{html.Encode(m.Subject)}</a> to {html.Encode(m.To)}</li>").Reverse()) + "</ul>",
        "text/html"));
    app.MapGet("/mail/{index:int}", (int index) => mailbox.All.ElementAtOrDefault(index) is { } mail
        ? Results.Content(mail.Html, "text/html")
        : Results.NotFound());
}

app.MapGet("/orders", () => "Orders: you have the permission to see them.").RequirePermission(DemoPermissions.Orders.View);
app.MapGet("/invoices", () => "Invoices: you have the permission to see them.").RequirePermission(DemoPermissions.Invoices.View);

app.MapAuthWayAccount();
if (app.Services.GetService<ServerOptions>() is not null)
    app.MapAuthWayServer();

// The public demo: anyone may open the panel.
app.UseAuthWay().AllowAnonymous();

// Administrators of groups, chosen in the panel, manage their members here.
app.UseAuthWayGroups();

app.Run();
