using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Kododo.AuthWay.Server;

/// <summary>
/// A consent is a permanent authorization of the engine, apart from those of the tokens: when a stolen token ends the
/// tokens of one sign-in, the consent stays.
/// </summary>
internal sealed class ConnectedApps(
    IServiceScopeFactory scopes, IDataProtectionProvider protection, ServerOptions options, ISecurityEvents events, TimeProvider time,
    ServerLogout logout)
    : IConnectedApps
{
    public const string AnswerParameter = "authway_consent";

    private static readonly TimeSpan QuestionFor = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan AnswerFor = TimeSpan.FromMinutes(5);

    private ITimeLimitedDataProtector Questions =>
        protection.CreateProtector("Kododo.AuthWay.Server.Question", "v1").ToTimeLimitedDataProtector();

    private ITimeLimitedDataProtector Answers =>
        protection.CreateProtector("Kododo.AuthWay.Server.Answer", "v1").ToTimeLimitedDataProtector();

    public string Ask(ConsentQuestion question) => Questions.Protect(JsonSerializer.Serialize(question), QuestionFor);

    public ConsentQuestion? FindQuestion(string? ticket) => Open<ConsentQuestion>(Questions, ticket);

    /// <summary>What the user just answered to this request; <c>null</c> when they were not asked.</summary>
    public bool? FindAnswer(string? ticket, string userId, string appId, ImmutableArray<string> asked) =>
        Open<Answer>(Answers, ticket) is { } answer && answer.UserId == userId && answer.AppId == appId
        && asked.All(s => answer.Scopes.Contains(s))
            ? answer.Allow
            : null;

    public async Task<bool> IsAllowedAsync(string userId, string appId, ImmutableArray<string> asked, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        await foreach (var consent in FindConsentsAsync(authorizations, userId, appId, cancellationToken))
            if (await authorizations.HasScopesAsync(consent, asked, cancellationToken))
                return true;
        return false;
    }

    public async Task<string> AnswerAsync(ConsentQuestion question, string? userName, bool allow, CancellationToken cancellationToken)
    {
        if (allow)
        {
            await SaveAsync(question, cancellationToken);
            await events.RecordAsync(new SecurityEvent(
                SecurityEventTypes.AppAllowed, question.UserId, userName,
                new Dictionary<string, string?> { ["app"] = question.AppName }), cancellationToken);
        }
        var answer = new Answer(question.UserId, question.AppId, question.Scopes, allow);
        return QueryHelpers.AddQueryString(
            question.ReturnUrl, AnswerParameter, Answers.Protect(JsonSerializer.Serialize(answer), AnswerFor));
    }

    private async Task SaveAsync(ConsentQuestion question, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var now = time.GetUtcNow();
        var all = question.Scopes.ToHashSet(StringComparer.Ordinal);
        object? first = null;
        await foreach (var consent in FindConsentsAsync(authorizations, question.UserId, question.AppId, cancellationToken))
        {
            first ??= consent;
            all.UnionWith(await authorizations.GetScopesAsync(consent, cancellationToken));
        }
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = question.AppId,
            CreationDate = now,
            Status = Statuses.Valid,
            Subject = question.UserId,
            Type = AuthorizationTypes.Permanent,
        };
        descriptor.Scopes.UnionWith(all);
        if (first is null)
            await authorizations.CreateAsync(descriptor, cancellationToken);
        else
            await authorizations.UpdateAsync(first, descriptor, cancellationToken);
    }

    public async Task<IReadOnlyList<ConnectedApp>> GetAsync(string userId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>();
        var consents = await db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().AsNoTracking()
            .Where(a => a.Subject == userId && a.Status == Statuses.Valid && a.Type == AuthorizationTypes.Permanent)
            .Select(a => new { App = (Guid?)a.Application!.Id, a.CreationDate, a.Scopes })
            .ToListAsync(cancellationToken);
        // Most are expired: they are kept for a while to notice when one is used twice.
        var now = time.GetUtcNow().UtcDateTime;
        var tokens = await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => t.Subject == userId && t.Status == Statuses.Valid && t.ExpirationDate > now
                && (t.Type == TokenTypeIdentifiers.RefreshToken || t.Type == TokenTypeIdentifiers.AccessToken))
            .Select(t => new { App = (Guid?)t.Application!.Id, t.CreationDate, t.Authorization!.Scopes })
            .ToListAsync(cancellationToken);
        var ids = consents.Select(c => c.App).Concat(tokens.Select(t => t.App)).OfType<Guid>().Distinct().ToList();
        var apps = await db.Set<OpenIddictEntityFrameworkCoreApplication<Guid>>().AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.DisplayName, a.ClientId })
            .ToListAsync(cancellationToken);

        return
        [
            .. from app in apps
               let mine = consents.Where(c => c.App == app.Id).ToList()
               let live = tokens.Where(t => t.App == app.Id).ToList()
               let names = mine.Select(c => c.Scopes).Concat(live.Select(t => t.Scopes)).SelectMany(Read).Distinct()
               orderby app.DisplayName
               select new ConnectedApp(
                   app.Id.ToString(), app.DisplayName ?? app.ClientId ?? "", Describe(names),
                   Utc(mine.Max(c => c.CreationDate)), Utc(live.Max(t => t.CreationDate))),
        ];

        static string[] Read(string? json) => string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<string[]>(json) ?? [];

        static DateTimeOffset? Utc(DateTime? time) =>
            time is { } value ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : null;
    }

    public async Task<bool> RevokeAsync(string userId, string? userName, string appId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(appId, out _))
            return false;
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        if (await applications.FindByIdAsync(appId, cancellationToken) is not { } app)
            return false;
        // The consent first: a token made meanwhile ends with the rest.
        var ended = await services.GetRequiredService<IOpenIddictAuthorizationManager>()
            .RevokeAsync(userId, appId, Statuses.Valid, null, cancellationToken);
        ended += await services.GetRequiredService<IOpenIddictTokenManager>()
            .RevokeAsync(userId, appId, Statuses.Valid, null, cancellationToken);
        if (ended == 0)
            return false;
        await logout.EndAppAsync(Guid.Parse(appId), userId);
        await events.RecordAsync(new SecurityEvent(
            SecurityEventTypes.AppRevoked, userId, userName,
            new Dictionary<string, string?>
            {
                ["app"] = await applications.GetDisplayNameAsync(app, cancellationToken)
                    ?? await applications.GetClientIdAsync(app, cancellationToken),
            }), cancellationToken);
        return true;
    }

    public async Task RemoveUserAsync(string userId)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>();
        await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().Where(t => t.Subject == userId).ExecuteDeleteAsync();
        await db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().Where(a => a.Subject == userId).ExecuteDeleteAsync();
    }

    public IReadOnlyList<AppScope> Describe(IEnumerable<string> names) =>
    [
        .. from name in names
           where name != Scopes.OpenId
           let api = options.ApiOf(name)
           select new AppScope(name, api is null ? null : api.Title ?? api.Name, api?.Descriptions.TryGetValue(name, out var text) is true ? text : null),
    ];

    private static IAsyncEnumerable<object> FindConsentsAsync(
        IOpenIddictAuthorizationManager authorizations, string userId, string appId, CancellationToken cancellationToken) =>
        authorizations.FindAsync(userId, appId, Statuses.Valid, AuthorizationTypes.Permanent, null, cancellationToken);

    private static T? Open<T>(ITimeLimitedDataProtector protector, string? ticket) where T : class
    {
        try
        {
            return string.IsNullOrEmpty(ticket) ? null : JsonSerializer.Deserialize<T>(protector.Unprotect(ticket));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private sealed record Answer(string UserId, string AppId, string[] Scopes, bool Allow);
}
