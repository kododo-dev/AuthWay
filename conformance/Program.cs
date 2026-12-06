using System.Security.Cryptography.X509Certificates;
using Kododo.AuthWay;
using Kododo.AuthWay.Account;
using Kododo.AuthWay.Identity;
using Kododo.AuthWay.PostgreSQL;
using Kododo.AuthWay.Server;
using Microsoft.AspNetCore.Identity;

// A server only for the OpenID conformance suite; see README.md. Never for anything else: its passwords are public.
const string Suite = "https://localhost.emobix.co.uk:8443/test/a/authway/";
const string Secret = "only-for-the-conformance-suite-32-characters";

var builder = WebApplication.CreateBuilder(args);
var issuer = builder.Configuration["Issuer"] ?? "https://host.docker.internal:5443";
builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(new Uri(issuer).Port, l => l.UseHttps(
    X509CertificateLoader.LoadPkcs12(X509Certificate2.CreateFromPemFile(builder.Configuration["Cert"]!, builder.Configuration["Key"]!).Export(X509ContentType.Pfx), null))));
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
builder.AddAuthWay(x =>
{
    x.UsePostgreSql(builder.Configuration.GetConnectionString("Db")!);
    x.AddSessions();
    x.AddAccountPages(o => o.Title = "AuthWay conformance");
    x.AddServer(s =>
    {
        s.Issuer = issuer;
        // The certificate of the suite is its own.
        s.BackchannelHttpHandler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        };
        foreach (var id in new[] { "suite1", "suite2" })
            s.AddClient(id, c =>
            {
                c.Secret = Secret;
                c.RedirectUris = [Suite + "callback"];
                c.PostLogoutRedirectUris = [Suite + "post_logout_redirect"];
                c.BackChannelLogoutUri = builder.Configuration.GetValue<bool>("BackChannel") ? Suite + "backchannel_logout" : null;
                c.Scopes = ["profile", "email"];
                c.AllowRefreshTokens = true;
                // The basic plan of the suite does not use it.
                c.RequirePkce = false;
            });
    });
});

var app = builder.Build();
app.MapGet("/", () => "AuthWay conformance");
app.MapAuthWayAccount();
app.MapAuthWayServer();
await app.StartAsync();

await using (var scope = app.Services.CreateAsyncScope())
{
    var users = scope.ServiceProvider.GetRequiredService<UserManager<AuthWayUser>>();
    if (await users.FindByNameAsync("tester") is null)
    {
        var result = await users.CreateAsync(
            new AuthWayUser { UserName = "tester", Email = "tester@example.com", EmailConfirmed = true }, "Conformance-Passw0rd!");
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }
}

await app.WaitForShutdownAsync();
