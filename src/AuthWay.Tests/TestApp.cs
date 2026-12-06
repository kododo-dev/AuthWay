using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.UI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay.Tests;

/// <summary>An application's own user type, with fields AuthWay shows read-only.</summary>
public class AppUser : IdentityUser<Guid>
{
    public string? FirstName { get; set; }

    [System.ComponentModel.DataAnnotations.Display(Name = "Team")]
    public string? Department { get; set; }
}

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options);

/// <summary>
/// A test application with ASP.NET Core Identity of its own (an in-memory database) and the AuthWay panel at
/// <c>/auth</c>. A request with the <c>X-User</c> header is signed in as the user with that id.
/// </summary>
internal sealed class TestApp : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    private TestApp(WebApplication app, SqliteConnection connection)
    {
        App = app;
        Client = app.GetTestClient();
        _connection = connection;
    }

    public WebApplication App { get; }

    public HttpClient Client { get; }

    public static async Task<TestApp> StartAsync(
        bool roles = true,
        bool database = true,
        Action<RouteGroupBuilder>? decide = null,
        Action<AuthWayBuilder>? configure = null,
        Action<IServiceCollection>? services = null,
        Action<WebApplication>? endpoints = null,
        Action<WebApplicationBuilder>? host = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        host?.Invoke(builder);

        var inMemory = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(inMemory));
        var identity = builder.Services.AddIdentityCore<AppUser>(o => o.Password.RequiredLength = 8);
        if (roles)
            identity.AddRoles<IdentityRole<Guid>>();
        identity.AddEntityFrameworkStores<AppDbContext>();

        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Test", null);
        services?.Invoke(builder.Services);

        // AuthWay's tables in SQLite, which exist as long as a connection is open.
        var connection = new SqliteConnection($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        builder.AddAuthWay<AppUser, Guid>(x =>
        {
            if (database)
                x.UseDatabase((_, options, _) => options.UseSqlite(connection.ConnectionString));
            x.AddUiEditor();
            configure?.Invoke(x);
        });
        // There are no migrations for SQLite.
        foreach (var migrator in builder.Services.Where(s => s.ImplementationType == typeof(Migrator<Guid>)).ToList())
            builder.Services.Remove(migrator);

        var app = builder.Build();
        if (database)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AuthWayDbContext<Guid>>().Database.EnsureCreatedAsync();
            if (scope.ServiceProvider.GetService<AuthWayServerDbContext>() is { } server)
                await server.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        }

        app.UseAuthentication();
        app.UseAuthorization();
        endpoints?.Invoke(app);
        var group = app.UseAuthWay();
        (decide ?? (g => g.AllowAnonymous()))(group);
        await app.StartAsync();
        return new TestApp(app, connection);
    }

    public async Task<HttpStatusCode> GetAsync(string url, string? asUser, string type = "Identity.Application") =>
        (await SendAsync(url, asUser, type)).StatusCode;

    public async Task<HttpResponseMessage> SendAsync(string url, string? asUser, string type = "Identity.Application")
    {
        var message = new HttpRequestMessage(HttpMethod.Get, url);
        if (asUser is not null)
            message.Headers.Add("X-User", asUser);
        message.Headers.Add("X-Type", type);
        return await Client.SendAsync(message);
    }

    public async Task<string> CreateRoleAsync(string name) => (await PostAsync<IdResult>("CreateRole", new { name })).Id;

    public async Task<string> CreateGroupAsync(string name, string? parentId = null) =>
        (await PostAsync<IdResult>("CreateGroup", new { name, parentId })).Id;

    /// <summary>A request that must succeed.</summary>
    public async Task DoAsync(string request, object body)
    {
        var response = await PostAsync(request, body);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{request}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    public Task<HttpResponseMessage> PostAsync(string request, object? body = null, string? asUser = null)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, $"/auth/api/{request}")
        {
            Content = JsonContent.Create(body ?? new { }),
        };
        if (asUser is not null)
            message.Headers.Add("X-User", asUser);
        return Client.SendAsync(message);
    }

    public async Task<T> PostAsync<T>(string request, object? body = null)
    {
        var response = await PostAsync(request, body);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{request}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    public async Task<string> CreateUserAsync(string userName, string? email = null, string? password = null) =>
        (await PostAsync<IdResult>("CreateUser", new { userName, email, emailConfirmed = true, password })).Id;

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        await _connection.DisposeAsync();
    }
}

/// <summary>
/// Signs a request in as the user in <c>X-User</c>, with the authentication type in <c>X-Type</c> and the roles in
/// <c>X-Roles</c>.
/// </summary>
internal sealed class HeaderAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers["X-User"].FirstOrDefault() is not { } id)
            return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id)], Request.Headers["X-Type"].FirstOrDefault() ?? "Identity.Application");
        foreach (var role in Request.Headers["X-Roles"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries))
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}

internal sealed record IdResult(string Id);
