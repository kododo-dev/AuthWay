using System.Text.Json;
using System.Text.RegularExpressions;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Kododo.AuthWay.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Kododo.AuthWay.Server;

internal sealed partial class ServerAdmin(
    AuthWayServerDbContext db,
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens,
    ServerOptions options,
    ServerApis apis,
    ServerKeys keys,
    ServerLogout logout,
    ServerOrigins origins,
    ISecurityEvents events,
    AuthWayOptions authWay,
    TimeProvider time,
    IServiceProvider services) : IServerAdmin
{
    private const int MaxSecrets = 5;
    private const int MaxUris = 30;
    private static readonly string[] Standard = [Scopes.Profile, Scopes.Email, Scopes.Roles];

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:/-]{0,99}$")]
    private static partial Regex NamePattern();

    private bool CanAskConsent => services.GetService<IAccountSettings>() is not null;

    public async Task<IReadOnlyList<AppSummary>> GetAppsAsync(CancellationToken cancellationToken)
    {
        var people = await People(null)
            .GroupBy(x => x.App)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        var used = await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => t.Application != null)
            .GroupBy(t => t.Application!.Id)
            .Select(g => new { g.Key, Last = g.Max(t => t.CreationDate) })
            .ToDictionaryAsync(x => x.Key, x => x.Last, cancellationToken);

        var result = new List<AppSummary>();
        await foreach (var app in applications.ListAsync(cancellationToken: cancellationToken))
        {
            var id = Guid.Parse((await applications.GetIdAsync(app, cancellationToken))!);
            result.Add(await SummaryAsync(app, people.GetValueOrDefault(id), used.GetValueOrDefault(id), cancellationToken));
        }
        return [.. result.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task<AppDetails> GetAppAsync(string id, CancellationToken cancellationToken)
    {
        var app = await FindAsync(id, cancellationToken);
        var guid = Guid.Parse(id);
        var used = await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => t.Application!.Id == guid).MaxAsync(t => t.CreationDate, cancellationToken);
        var descriptor = await DescribeAsync(app, cancellationToken);
        return new AppDetails(
            await SummaryAsync(app, await People(guid).CountAsync(cancellationToken), used, cancellationToken),
            new AppSettings(
                descriptor.DisplayName ?? "",
                [.. descriptor.RedirectUris.Select(u => u.OriginalString)],
                [.. descriptor.PostLogoutRedirectUris.Select(u => u.OriginalString)],
                [.. ScopesOf(descriptor)],
                descriptor.Permissions.Contains(Permissions.GrantTypes.RefreshToken),
                descriptor.ConsentType == ConsentTypes.Explicit,
                ServerLogout.FindUri(descriptor.Properties)),
            [.. ServerApps.Read(descriptor.Properties).OrderByDescending(s => s.CreatedAt).Select(s => new AppSecret(s.Id, s.CreatedAt, s.ExpiresAt))],
            [
                .. Standard.Select(s => new ScopeChoice(s, null, null)),
                .. options.Current.SelectMany(a => a.Scopes.Select(s =>
                    new ScopeChoice(s, a.Title ?? a.Name, a.Descriptions.TryGetValue(s, out var text) ? text : null))),
            ],
            CanAskConsent);
    }

    public async Task<(IReadOnlyList<AppUser> Items, int Total)> GetAppUsersAsync(
        string id, int page, int pageSize, CancellationToken cancellationToken)
    {
        await FindAsync(id, cancellationToken);
        var guid = Guid.Parse(id);
        pageSize = Math.Clamp(pageSize, 1, 100);
        page = Math.Clamp(page, 1, int.MaxValue / pageSize);
        var people = People(guid).Select(p => p.Subject);
        var total = await people.CountAsync(cancellationToken);
        var ids = await people.OrderBy(s => s).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var allowed = await db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().AsNoTracking()
            .Where(a => a.Application!.Id == guid && ids.Contains(a.Subject!) && a.Status == Statuses.Valid
                && a.Type == AuthorizationTypes.Permanent)
            .GroupBy(a => a.Subject!)
            .Select(g => new { g.Key, At = g.Max(a => a.CreationDate) })
            .ToDictionaryAsync(x => x.Key, x => x.At, cancellationToken);
        var used = await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => t.Application!.Id == guid && ids.Contains(t.Subject!))
            .GroupBy(t => t.Subject!)
            .Select(g => new { g.Key, At = g.Max(t => t.CreationDate) })
            .ToDictionaryAsync(x => x.Key, x => x.At, cancellationToken);
        return ([.. ids.Select(u => new AppUser(u, Utc(allowed.GetValueOrDefault(u)), Utc(used.GetValueOrDefault(u))))], total);
    }

    public async Task<(string Id, string? Secret)> CreateAppAsync(NewApp app, CancellationToken cancellationToken)
    {
        var clientId = app.ClientId.Trim();
        if (!IdPattern().IsMatch(clientId))
            throw DirectoryException.Invalid("clientId", "Use letters, digits, dots and hyphens, up to 100.");
        if (app.Kind is not ("web" or "public" or "machine"))
            throw DirectoryException.Invalid("kind", "Choose what it is.");
        if (await applications.FindByClientIdAsync(clientId, cancellationToken) is not null
            || options.Clients.Any(c => c.Id.Equals(clientId, StringComparison.OrdinalIgnoreCase)))
            throw DirectoryException.Invalid("clientId", "Another application has this id.");
        if (options.Current.Any(a => a.Name.Equals(clientId, StringComparison.OrdinalIgnoreCase)))
            throw DirectoryException.Invalid("clientId", "An API has this name.");
        var machine = app.Kind == "machine";
        var client = new ServerClient(clientId)
        {
            Name = CheckName(app.Name),
            RedirectUris = machine ? [] : [CheckUri(app.RedirectUri ?? "", "redirectUri")],
            Scopes = machine ? [] : [Scopes.Profile, Scopes.Email],
            RequireConsent = !machine && CanAskConsent,
            AllowClientCredentials = machine,
            // The engine wants one; nobody knows it, and those of the panel are used instead.
            Secret = app.Kind == "public" ? null : ServerApps.NewSecret(default, 1).Text,
        };
        var descriptor = ServerStart.Describe(client);
        string? secret = null;
        if (client.Secret is not null)
        {
            (secret, var stored) = ServerApps.NewSecret(time.GetUtcNow(), 12);
            ServerApps.Write(descriptor.Properties, [stored]);
        }
        object created;
        try
        {
            created = await applications.CreateAsync(descriptor, cancellationToken);
            origins.Invalidate();
        }
        catch (Exception e) when (e is OpenIddictExceptions.ValidationException or DbUpdateException)
        {
            throw DirectoryException.Invalid("clientId", "Another application has this id.");
        }
        await RecordAsync(SecurityEventTypes.AppCreated, client.Name!);
        return ((await applications.GetIdAsync(created, cancellationToken))!, secret);
    }

    public async Task SaveAppAsync(string id, AppSettings settings, CancellationToken cancellationToken)
    {
        var app = await FindOwnAsync(id, cancellationToken);
        var old = await DescribeAsync(app, cancellationToken);
        var machine = KindOf(old) == "machine";
        var oldScopes = ScopesOf(old).ToHashSet(StringComparer.Ordinal);
        var scopes = settings.Scopes.Distinct(StringComparer.Ordinal).ToList();
        // One it has already may belong to an API that is gone.
        if (scopes.FirstOrDefault(s => !oldScopes.Contains(s) && !Standard.Contains(s) && options.ApiOf(s) is null) is { } unknown)
            throw DirectoryException.Invalid("scopes", $"The scope {unknown} does not exist.");
        if (settings.RequireConsent && !machine && !CanAskConsent)
            throw DirectoryException.Invalid("requireConsent", "Asking users for consent needs the account pages.");
        if (settings.RedirectUris.Length + settings.PostLogoutRedirectUris.Length > MaxUris)
            throw DirectoryException.Invalid("redirectUris", $"There may be up to {MaxUris} addresses.");
        if (!machine && settings.RedirectUris.Length == 0)
            throw DirectoryException.Invalid("redirectUris", "Give an address to come back to.");

        var logoutUri = machine ? null : Empty(settings.BackChannelLogoutUri);
        if (logoutUri is not null && (logoutUri.Length > 500 || !options.IsLogoutUri(logoutUri)))
            throw DirectoryException.Invalid("backChannelLogoutUri", $"The address \"{logoutUri}\" cannot be used. It has to begin with https:// and have no #.");

        var client = new ServerClient(old.ClientId!)
        {
            Name = CheckName(settings.Name),
            Secret = old.ClientSecret,
            RedirectUris = machine ? [] : [.. settings.RedirectUris.Select(u => CheckUri(u, "redirectUris")).Distinct()],
            PostLogoutRedirectUris = machine ? [] : [.. settings.PostLogoutRedirectUris.Select(u => CheckUri(u, "redirectUris")).Distinct()],
            Scopes = scopes,
            AllowRefreshTokens = !machine && settings.AllowRefreshTokens,
            RequireConsent = !machine && settings.RequireConsent,
            AllowClientCredentials = machine,
        };
        var descriptor = ServerStart.Describe(client);
        descriptor.Properties.Clear();
        foreach (var (key, value) in old.Properties)
            descriptor.Properties[key] = value;
        ServerLogout.SetUri(descriptor.Properties, logoutUri);
        await UpdateAsync(app, descriptor, cancellationToken);
        await RecordAsync(SecurityEventTypes.AppChanged, client.Name!);
    }

    public async Task SetAppEnabledAsync(string id, bool enabled, CancellationToken cancellationToken)
    {
        var app = await FindAsync(id, cancellationToken);
        var descriptor = await DescribeAsync(app, cancellationToken);
        if (descriptor.Properties.ContainsKey(ServerApps.Disabled) != enabled)
            return;
        if (enabled)
            descriptor.Properties.Remove(ServerApps.Disabled);
        else
            descriptor.Properties[ServerApps.Disabled] = JsonSerializer.SerializeToElement(true);
        await UpdateAsync(app, descriptor, cancellationToken);
        // Consents stay: they count again when it is turned on.
        if (!enabled)
        {
            await tokens.RevokeByApplicationIdAsync(id, cancellationToken);
            await logout.EndAppAsync(Guid.Parse(id), null);
        }
        await RecordAsync(enabled ? SecurityEventTypes.AppEnabled : SecurityEventTypes.AppDisabled, NameOf(descriptor));
    }

    public async Task SetAppRolesAsync(string id, string[] roles, CancellationToken cancellationToken)
    {
        var app = await FindOwnAsync(id, cancellationToken);
        var descriptor = await DescribeAsync(app, cancellationToken);
        if (KindOf(descriptor) != "machine")
            throw new DirectoryException(DirectoryError.Conflict, "Only an application that calls APIs on its own has roles.");
        var existing = (await services.GetRequiredService<IUserDirectory>().GetRolesAsync(cancellationToken))
            .Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var wanted = roles.Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (wanted.FirstOrDefault(r => !existing.Contains(r)) is { } unknown)
            throw DirectoryException.Invalid("roles", $"The role {unknown} does not exist.");
        if (wanted.FirstOrDefault(authWay.RolesWithAllPermissions.Contains) is { } all)
            throw DirectoryException.Invalid("roles", $"The role {all} has all permissions. Give the application a role with only the permissions it needs.");
        var before = ServerApps.ReadRoles(descriptor.Properties);
        ServerApps.WriteRoles(descriptor.Properties, wanted);
        if (before.SequenceEqual(ServerApps.ReadRoles(descriptor.Properties)))
            return;
        await UpdateAsync(app, descriptor, cancellationToken);
        await events.RecordAsync(new SecurityEvent(SecurityEventTypes.AppRolesChanged, Details: new Dictionary<string, string?>
        {
            ["app"] = NameOf(descriptor),
            ["roles"] = wanted.Length == 0 ? null : string.Join(", ", wanted.Order(StringComparer.Ordinal)),
        }));
    }

    public async Task DeleteAppAsync(string id, CancellationToken cancellationToken)
    {
        var app = await FindOwnAsync(id, cancellationToken);
        var name = NameOf(await DescribeAsync(app, cancellationToken));
        try
        {
            await applications.DeleteAsync(app, cancellationToken);
            origins.Invalidate();
        }
        catch (OpenIddictExceptions.ConcurrencyException)
        {
            throw Changed();
        }
        await RecordAsync(SecurityEventTypes.AppDeleted, name);
    }

    public async Task<string> CreateSecretAsync(string id, int months, CancellationToken cancellationToken)
    {
        if (months is < 1 or > 24)
            throw DirectoryException.Invalid("months", "Give a number from 1 to 24.");
        var app = await FindOwnAsync(id, cancellationToken);
        var descriptor = await DescribeAsync(app, cancellationToken);
        if (descriptor.ClientSecret is null)
            throw new DirectoryException(DirectoryError.Conflict, "This application has no secrets.");
        var now = time.GetUtcNow();
        var live = ServerApps.Read(descriptor.Properties).Where(s => s.ExpiresAt > now).ToList();
        if (live.Count >= MaxSecrets)
            throw new DirectoryException(DirectoryError.Conflict, $"There may be up to {MaxSecrets} secrets. Delete one first.");
        var (text, stored) = ServerApps.NewSecret(now, months);
        ServerApps.Write(descriptor.Properties, [.. live, stored]);
        await UpdateAsync(app, descriptor, cancellationToken);
        await RecordAsync(SecurityEventTypes.AppSecretCreated, NameOf(descriptor));
        return text;
    }

    public async Task DeleteSecretAsync(string id, string secretId, CancellationToken cancellationToken)
    {
        var app = await FindOwnAsync(id, cancellationToken);
        var descriptor = await DescribeAsync(app, cancellationToken);
        var secrets = ServerApps.Read(descriptor.Properties);
        if (secrets.All(s => s.Id != secretId))
            throw DirectoryException.NotFound("The secret does not exist.");
        ServerApps.Write(descriptor.Properties, secrets.Where(s => s.Id != secretId));
        await UpdateAsync(app, descriptor, cancellationToken);
        await RecordAsync(SecurityEventTypes.AppSecretDeleted, NameOf(descriptor));
    }

    public async Task RevokeUsersAsync(string id, CancellationToken cancellationToken)
    {
        var app = await FindAsync(id, cancellationToken);
        await authorizations.RevokeByApplicationIdAsync(id, cancellationToken);
        await tokens.RevokeByApplicationIdAsync(id, cancellationToken);
        await logout.EndAppAsync(Guid.Parse(id), null);
        await RecordAsync(SecurityEventTypes.AppUsersRevoked, NameOf(await DescribeAsync(app, cancellationToken)));
    }

    public async Task<ApiList> GetApisAsync(CancellationToken cancellationToken)
    {
        await apis.ReloadAsync(cancellationToken);
        var uses = await CountScopesAsync(cancellationToken);
        return new ApiList(
            [.. Standard.Select(s => new ScopeUse(s, null, uses.GetValueOrDefault(s)))],
            [
                .. from api in options.Current
                   let code = options.Apis.FirstOrDefault(a => a.Name == api.Name)
                   let codeMode = options.ModeOf(code ?? new ServerApi(api.Name))
                   orderby api.Title ?? api.Name
                   select new ApiInfo(
                       api.Name, api.Title ?? api.Name, code is not null,
                       [.. api.Scopes.Select(s => new ScopeUse(s, api.Descriptions.TryGetValue(s, out var text) ? text : null, uses.GetValueOrDefault(s)))],
                       [.. api.Permissions],
                       code is not null && ReferenceEquals(code, api) || api.PermissionMode is null ? null : ModeText(api.PermissionMode.Value),
                       ModeText(codeMode),
                       api.AccessTokenLifetime is { } lifetime ? (int)lifetime.TotalMinutes : null),
            ],
            ModeText(options.Permissions),
            (int)options.AccessTokenLifetime.TotalMinutes);
    }

    public async Task SaveApiAsync(ApiSettings api, bool isNew, CancellationToken cancellationToken)
    {
        await apis.ReloadAsync(cancellationToken);
        var name = api.Name.Trim();
        PermissionMode? mode = null;
        if (!string.IsNullOrEmpty(api.Mode))
            mode = Enum.TryParse<PermissionMode>(api.Mode, true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : throw DirectoryException.Invalid("mode", "Choose how it learns the permissions.");
        var current = options.Current.FirstOrDefault(a => a.Name == name);
        var fromCode = options.Apis.Any(a => a.Name == name);
        var row = await db.Apis.FirstOrDefaultAsync(a => a.Name == name, cancellationToken);
        if (isNew && (current is not null || row is not null))
            throw DirectoryException.Invalid("name", "Another API has this name.");
        if (isNew && (options.IsTaken(name) || await applications.FindByClientIdAsync(name, cancellationToken) is not null))
            throw DirectoryException.Invalid("name", "An application or the server itself has this name.");
        if (!isNew && !fromCode && row is null)
            throw DirectoryException.NotFound("The API does not exist.");

        StoredApi stored;
        if (fromCode)
        {
            stored = new StoredApi { Mode = mode };
        }
        else
        {
            stored = Check(api, name, isNew) with { Mode = mode };
            var gone = (current?.Scopes ?? []).Except(stored.Scopes.Select(s => s.Name)).ToList();
            await NotUsedAsync(gone, cancellationToken);
        }
        if (row is null)
            db.Apis.Add(row = new DbServerApi { Name = name });
        row.Value = JsonSerializer.Serialize(stored);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            throw Changed();
        }
        await apis.ReloadAsync(cancellationToken);
        await RecordAsync(SecurityEventTypes.ApiSaved, stored.Title ?? current?.Title ?? name, mode is { } m ? ModeText(m) : null);
    }

    public async Task DeleteApiAsync(string name, CancellationToken cancellationToken)
    {
        if (options.Apis.Any(a => a.Name == name))
            throw new DirectoryException(DirectoryError.Conflict, "This API is set in the code of the application.");
        if (await db.Apis.FirstOrDefaultAsync(a => a.Name == name, cancellationToken) is not { } row)
            throw DirectoryException.NotFound("The API does not exist.");
        var stored = ServerApis.Read(row.Value);
        await NotUsedAsync(stored.Scopes.Select(s => s.Name).Where(s => options.ApiOf(s)?.Name == name), cancellationToken);
        db.Apis.Remove(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            throw Changed();
        }
        await apis.ReloadAsync(cancellationToken);
        await RecordAsync(SecurityEventTypes.ApiDeleted, stored.Title ?? name);
    }

    public Task<KeyList> GetKeysAsync(CancellationToken cancellationToken) => keys.ListAsync(cancellationToken);

    public async Task CreateKeyAsync(CancellationToken cancellationToken)
    {
        if (!await keys.CreateNextAsync(cancellationToken))
            throw new DirectoryException(DirectoryError.Conflict, "A new key is already waiting.");
        await events.RecordAsync(new SecurityEvent(SecurityEventTypes.KeyCreated), cancellationToken);
    }

    private StoredApi Check(ApiSettings api, string name, bool isNew)
    {
        if (isNew && !NamePattern().IsMatch(name))
            throw DirectoryException.Invalid("name", "Use letters, digits, dots and hyphens, up to 100.");
        if (api.Title?.Trim().Length > 100)
            throw DirectoryException.Invalid("title", "Use up to 100 characters.");
        if (api.AccessTokenMinutes is < 1 or > 1440)
            throw DirectoryException.Invalid("accessTokenMinutes", "Give a number from 1 to 1440.");
        var scopes = api.Scopes.Select(s => new ApiScope(s.Name.Trim(), Empty(s.Description))).ToArray();
        if (scopes.Length is 0 or > 50)
            throw DirectoryException.Invalid("scopes", "Give from 1 to 50 scopes.");
        foreach (var scope in scopes)
        {
            if (!NamePattern().IsMatch(scope.Name))
                throw DirectoryException.Invalid("scopes", $"The scope {scope.Name} may have letters, digits, dots and hyphens, up to 100.");
            if (scope.Description?.Length > 200)
                throw DirectoryException.Invalid("scopes", $"The description of {scope.Name} may have up to 200 characters.");
            if (Standard.Contains(scope.Name) || scope.Name is Scopes.OpenId or Scopes.OfflineAccess
                || scopes.Count(s => s.Name == scope.Name) > 1 || options.ApiOf(scope.Name) is { } other && other.Name != name)
                throw DirectoryException.Invalid("scopes", $"The scope {scope.Name} is already there.");
        }
        var permissions = api.Permissions.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct().ToArray();
        foreach (var permission in permissions)
        {
            try
            {
                PermissionNames.Validate(permission);
            }
            catch (ArgumentException)
            {
                throw DirectoryException.Invalid("permissions", $"{permission} is not a name of a permission.");
            }
        }
        return new StoredApi { Title = Empty(api.Title), Scopes = scopes, Permissions = permissions, Minutes = api.AccessTokenMinutes };
    }

    private async Task NotUsedAsync(IEnumerable<string> names, CancellationToken cancellationToken)
    {
        var uses = await CountScopesAsync(cancellationToken);
        if (names.FirstOrDefault(uses.ContainsKey) is { } used)
            throw new DirectoryException(DirectoryError.Conflict, $"Applications still use the scope {used}. Take it from them first.");
    }

    private async Task<Dictionary<string, int>> CountScopesAsync(CancellationToken cancellationToken)
    {
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        await foreach (var app in applications.ListAsync(cancellationToken: cancellationToken))
            foreach (var scope in ScopesOf(await DescribeAsync(app, cancellationToken)))
                uses[scope] = uses.GetValueOrDefault(scope) + 1;
        return uses;
    }

    private async Task<AppSummary> SummaryAsync(object app, int people, DateTime? used, CancellationToken cancellationToken)
    {
        var descriptor = await DescribeAsync(app, cancellationToken);
        var secrets = ServerApps.Read(descriptor.Properties);
        return new AppSummary(
            (await applications.GetIdAsync(app, cancellationToken))!,
            descriptor.ClientId!,
            NameOf(descriptor),
            KindOf(descriptor),
            descriptor.Properties.ContainsKey(ServerApps.FromCode),
            descriptor.Properties.ContainsKey(ServerApps.Disabled),
            people,
            Utc(used),
            secrets.Length == 0 ? null : secrets.Max(s => s.ExpiresAt),
            ServerApps.ReadRoles(descriptor.Properties));
    }

    /// <summary>The users of one application, or of each.</summary>
    private IQueryable<Person> People(Guid? app)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var consents = db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().AsNoTracking()
            .Where(a => a.Application != null && a.Subject != null && a.Status == Statuses.Valid && a.Type == AuthorizationTypes.Permanent)
            .Select(a => new Person { App = a.Application!.Id, Subject = a.Subject! });
        var live = db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => t.Application != null && t.Subject != null && t.Status == Statuses.Valid && t.ExpirationDate > now
                && (t.Type == TokenTypeIdentifiers.RefreshToken || t.Type == TokenTypeIdentifiers.AccessToken)
                && !t.Subject.StartsWith(ServerEndpoints.ClientPrefix))
            .Select(t => new Person { App = t.Application!.Id, Subject = t.Subject! });
        if (app is { } id)
        {
            consents = consents.Where(p => p.App == id);
            live = live.Where(p => p.App == id);
        }
        return consents.Union(live);
    }

    private async Task<object> FindAsync(string id, CancellationToken cancellationToken) =>
        Guid.TryParse(id, out _) && await applications.FindByIdAsync(id, cancellationToken) is { } app
            ? app
            : throw DirectoryException.NotFound("The application does not exist.");

    private async Task<object> FindOwnAsync(string id, CancellationToken cancellationToken)
    {
        var app = await FindAsync(id, cancellationToken);
        return (await applications.GetPropertiesAsync(app, cancellationToken)).ContainsKey(ServerApps.FromCode)
            ? throw new DirectoryException(DirectoryError.Conflict, "This application is set in the code.")
            : app;
    }

    private async Task<OpenIddictApplicationDescriptor> DescribeAsync(object app, CancellationToken cancellationToken)
    {
        var descriptor = new OpenIddictApplicationDescriptor();
        await applications.PopulateAsync(descriptor, app, cancellationToken);
        return descriptor;
    }

    private async Task UpdateAsync(object app, OpenIddictApplicationDescriptor descriptor, CancellationToken cancellationToken)
    {
        try
        {
            await applications.UpdateAsync(app, descriptor, cancellationToken);
            origins.Invalidate();
        }
        catch (OpenIddictExceptions.ConcurrencyException)
        {
            throw Changed();
        }
    }

    private Task RecordAsync(string type, string app, string? mode = null)
    {
        var details = new Dictionary<string, string?> { [type.StartsWith("app.api", StringComparison.Ordinal) ? "api" : "app"] = app };
        if (mode is not null)
            details["mode"] = mode;
        return events.RecordAsync(new SecurityEvent(type, Details: details));
    }

    private string CheckUri(string text, string field)
    {
        text = text.Trim();
        return text.Length <= 500 && options.IsRedirect(text)
            ? text
            : throw DirectoryException.Invalid(field, $"The address \"{text}\" cannot be used. It has to begin with https:// and have no * or #.");
    }

    private static string CheckName(string name) =>
        name.Trim() is { Length: > 0 and <= 100 } text ? text : throw DirectoryException.Invalid("name", "Give a name, up to 100 characters.");

    private static IEnumerable<string> ScopesOf(OpenIddictApplicationDescriptor app) =>
        app.Permissions.Where(p => p.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal))
            .Select(p => p[Permissions.Prefixes.Scope.Length..]);

    private static string KindOf(OpenIddictApplicationDescriptor app) =>
        app.RedirectUris.Count == 0 ? "machine" : app.ClientType == ClientTypes.Public ? "public" : "web";

    private static string NameOf(OpenIddictApplicationDescriptor app) => app.DisplayName ?? app.ClientId!;

    private static string ModeText(PermissionMode mode) => mode.ToString().ToLowerInvariant();

    private static string? Empty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static DateTimeOffset? Utc(DateTime? time) =>
        time is { } value ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : null;

    private static DirectoryException Changed() =>
        new(DirectoryError.Conflict, "Someone else has just changed it. Load the page again.");

    private sealed class Person
    {
        public Guid App { get; init; }

        public string Subject { get; init; } = "";
    }
}
