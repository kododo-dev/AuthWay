using System.Text.Json;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kododo.AuthWay.Settings;

/// <summary>The settings of signing in that the panel changes while the application runs.</summary>
internal interface ILoginSettings
{
    Task<LoginSettingsInfo> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(LoginSettings settings, string? userId, CancellationToken cancellationToken);
}

/// <summary>The settings of the account pages; implemented by their options.</summary>
internal interface IAccountSettings
{
    string Path { get; }

    bool AllowRegistration { get; set; }

    bool AllowDeletion { get; set; }

    IReadOnlySet<string> DisabledProviders { get; set; }
}

/// <param name="AllowRegistration"><c>null</c> without account pages; so are the others that may be.</param>
internal sealed record LoginSettings(
    bool? AllowRegistration,
    bool RequireConfirmedEmail,
    bool? AllowDeletion,
    int PasswordLength,
    int MaxFailedAttempts,
    int LockoutMinutes,
    int ReauthenticationMinutes,
    bool? Passkeys,
    string[] DisabledProviders);

/// <param name="ConfirmationFixed">The code asks for a confirmed account, which the panel cannot change.</param>
internal sealed record LoginSettingsInfo(LoginSettings Settings, LoginProvider[] Providers, bool ConfirmationFixed, bool CanSend);

internal sealed record LoginProvider(string Name, string Title);

/// <summary>
/// Keeps in the database only what differs from the code, and puts it into the options everything reads. Other
/// instances follow within a minute.
/// </summary>
internal sealed class LoginSettingsStore<TUser, TKey>(
    IServiceScopeFactory scopes,
    IOptions<IdentityOptions> identity,
    AuthWayOptions options,
    ISecurityEvents events,
    IServiceProvider services,
    ILogger<LoginSettingsStore<TUser, TKey>> logger) : BackgroundService, ILoginSettings
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    private const string Key = "login";

    private readonly IAccountSettings? _account = services.GetService<IAccountSettings>();
    private readonly SemaphoreSlim _lock = new(1);
    private LoginSettings? _code;

    /// <summary>As the code has it: taken before the database is read for the first time.</summary>
    private LoginSettings Code => _code ??= Current();

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // Not started without: rules made stricter in the panel would be gone.
        await ReloadAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ReloadAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(e, "The settings of signing in were not read; the next try is in a minute.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public async Task<LoginSettingsInfo> GetAsync(CancellationToken cancellationToken)
    {
        await ReloadAsync(cancellationToken);
        await using var scope = scopes.CreateAsyncScope();
        return new LoginSettingsInfo(
            Current(),
            await ProvidersAsync(scope.ServiceProvider),
            identity.Value.SignIn.RequireConfirmedAccount,
            CanSend(scope.ServiceProvider));
    }

    public async Task SaveAsync(LoginSettings settings, string? userId, CancellationToken cancellationToken)
    {
        await ReloadAsync(cancellationToken);
        var before = Current();
        await using var scope = scopes.CreateAsyncScope();
        settings = await CheckAsync(settings, before, userId, scope.ServiceProvider);

        var changes = Changes(before, settings);
        if (changes.Count == 0)
            return;

        var db = scope.ServiceProvider.GetRequiredService<AuthWayDbContext<TKey>>();
        var json = JsonSerializer.Serialize(Overrides(settings));
        if (await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, cancellationToken) is { } row)
            row.Value = json;
        else
            db.Settings.Add(new DbSetting { Key = Key, Value = json });
        await db.SaveChangesAsync(cancellationToken);
        await ReloadAsync(cancellationToken);
        await events.RecordAsync(new SecurityEvent(SecurityEventTypes.SettingsChanged, Details: changes), cancellationToken);
    }

    /// <summary>The settings as they can be saved: what the application does not have keeps its value.</summary>
    private async Task<LoginSettings> CheckAsync(
        LoginSettings settings, LoginSettings before, string? userId, IServiceProvider scoped)
    {
        settings = settings with
        {
            AllowRegistration = before.AllowRegistration is null ? null : settings.AllowRegistration ?? before.AllowRegistration,
            AllowDeletion = before.AllowDeletion is null ? null : settings.AllowDeletion ?? before.AllowDeletion,
            Passkeys = before.Passkeys is null ? null : settings.Passkeys ?? before.Passkeys,
            DisabledProviders = _account is null ? [] : [.. (settings.DisabledProviders ?? []).Distinct().Order(StringComparer.Ordinal)],
        };
        CheckRange(settings.PasswordLength, before.PasswordLength, 6, 128, "passwordLength");
        CheckRange(settings.MaxFailedAttempts, before.MaxFailedAttempts, 1, 100, "maxFailedAttempts");
        CheckRange(settings.LockoutMinutes, before.LockoutMinutes, 1, 10_080, "lockoutMinutes");
        CheckRange(settings.ReauthenticationMinutes, before.ReauthenticationMinutes, 0, 1_440, "reauthenticationMinutes");

        if (settings.RequireConfirmedEmail && !before.RequireConfirmedEmail)
        {
            if (!CanSend(scoped))
                throw new DirectoryException(DirectoryError.Conflict, "The application cannot send emails, so nobody could confirm theirs.");
            var users = scoped.GetRequiredService<UserManager<TUser>>();
            if (userId is not null && await users.FindByIdAsync(userId) is { EmailConfirmed: false })
                throw new DirectoryException(DirectoryError.Conflict, "Confirm your own email first; otherwise you could not sign in.");
        }
        return settings;
    }

    private static void CheckRange(int value, int before, int least, int most, string field)
    {
        // A value from the code stays, whatever it is.
        if (value != before && (value < least || value > most))
            throw DirectoryException.Invalid(field, $"Give a number from {least} to {most}.");
    }

    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var code = Code;
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthWayDbContext<TKey>>();
            var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(cancellationToken);
            Apply((json is null ? null : JsonSerializer.Deserialize<StoredLoginSettings>(json)) ?? new StoredLoginSettings(), code);
        }
        finally
        {
            _lock.Release();
        }
    }

    private LoginSettings Current() => new(
        _account?.AllowRegistration,
        identity.Value.SignIn.RequireConfirmedEmail,
        _account?.AllowDeletion,
        identity.Value.Password.RequiredLength,
        identity.Value.Lockout.MaxFailedAccessAttempts,
        Minutes(identity.Value.Lockout.DefaultLockoutTimeSpan),
        Minutes(options.ReauthenticationTime),
        _account is not null && identity.Value.Stores.SchemaVersion >= IdentitySchemaVersions.Version3 ? options.PasskeysEnabled : null,
        [.. (_account?.DisabledProviders ?? new HashSet<string>()).Order(StringComparer.Ordinal)]);

    private void Apply(StoredLoginSettings stored, LoginSettings code)
    {
        var rules = identity.Value;
        rules.SignIn.RequireConfirmedEmail = stored.RequireConfirmedEmail ?? code.RequireConfirmedEmail;
        rules.Password.RequiredLength = stored.PasswordLength ?? code.PasswordLength;
        rules.Lockout.MaxFailedAccessAttempts = stored.MaxFailedAttempts ?? code.MaxFailedAttempts;
        // Only when they change, not to round a time from the code.
        var lockout = stored.LockoutMinutes ?? code.LockoutMinutes;
        if (Minutes(rules.Lockout.DefaultLockoutTimeSpan) != lockout)
            rules.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(lockout);
        var reauthentication = stored.ReauthenticationMinutes ?? code.ReauthenticationMinutes;
        if (Minutes(options.ReauthenticationTime) != reauthentication)
            options.ReauthenticationTime = TimeSpan.FromMinutes(reauthentication);
        options.PasskeysEnabled = stored.Passkeys ?? code.Passkeys ?? true;
        if (_account is null)
            return;
        _account.AllowRegistration = stored.AllowRegistration ?? code.AllowRegistration ?? false;
        _account.AllowDeletion = stored.AllowDeletion ?? code.AllowDeletion ?? false;
        _account.DisabledProviders = (stored.DisabledProviders ?? code.DisabledProviders).ToHashSet(StringComparer.Ordinal);
    }

    private StoredLoginSettings Overrides(LoginSettings settings)
    {
        var code = Code;
        return new StoredLoginSettings
        {
            AllowRegistration = IfDiffers(settings.AllowRegistration, code.AllowRegistration),
            RequireConfirmedEmail = IfDiffers<bool>(settings.RequireConfirmedEmail, code.RequireConfirmedEmail),
            AllowDeletion = IfDiffers(settings.AllowDeletion, code.AllowDeletion),
            PasswordLength = IfDiffers<int>(settings.PasswordLength, code.PasswordLength),
            MaxFailedAttempts = IfDiffers<int>(settings.MaxFailedAttempts, code.MaxFailedAttempts),
            LockoutMinutes = IfDiffers<int>(settings.LockoutMinutes, code.LockoutMinutes),
            ReauthenticationMinutes = IfDiffers<int>(settings.ReauthenticationMinutes, code.ReauthenticationMinutes),
            Passkeys = IfDiffers(settings.Passkeys, code.Passkeys),
            DisabledProviders = settings.DisabledProviders.SequenceEqual(code.DisabledProviders) ? null : settings.DisabledProviders,
        };

        static T? IfDiffers<T>(T? value, T? fromCode) where T : struct =>
            EqualityComparer<T?>.Default.Equals(value, fromCode) ? null : value;
    }

    private static Dictionary<string, string?> Changes(LoginSettings before, LoginSettings after)
    {
        var changes = new Dictionary<string, string?>();
        foreach (var property in typeof(LoginSettings).GetProperties())
        {
            var value = Show(property.GetValue(after));
            if (Show(property.GetValue(before)) != value)
                changes[property.Name] = value;
        }
        return changes;

        static string? Show(object? value) => value is string[] list ? string.Join(", ", list) : value?.ToString();
    }

    private async Task<LoginProvider[]> ProvidersAsync(IServiceProvider scoped) =>
        _account is null
            ? []
            : [
                .. (await scoped.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync())
                    .Where(s => !string.IsNullOrEmpty(s.DisplayName))
                    .Select(s => new LoginProvider(s.Name, s.DisplayName!)),
            ];

    private static bool CanSend(IServiceProvider scoped) => scoped.GetService<IAccountLinks>()?.CanSend is true;

    private static int Minutes(TimeSpan time) => (int)Math.Ceiling(Math.Min(time.TotalMinutes, int.MaxValue));

    public override void Dispose()
    {
        _lock.Dispose();
        base.Dispose();
    }
}

/// <summary>What the panel changed; the rest is as in the code.</summary>
internal sealed class StoredLoginSettings
{
    public bool? AllowRegistration { get; init; }

    public bool? RequireConfirmedEmail { get; init; }

    public bool? AllowDeletion { get; init; }

    public int? PasswordLength { get; init; }

    public int? MaxFailedAttempts { get; init; }

    public int? LockoutMinutes { get; init; }

    public int? ReauthenticationMinutes { get; init; }

    public bool? Passkeys { get; init; }

    public string[]? DisabledProviders { get; init; }
}
