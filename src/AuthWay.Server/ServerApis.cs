using System.Text.Json;
using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kododo.AuthWay.Server;

/// <summary>Puts the APIs of the panel beside those of the code. Other instances follow within a minute.</summary>
internal sealed class ServerApis(
    IServiceScopeFactory scopes, ServerOptions options, ServerKeys keys, ILogger<ServerApis> logger) : BackgroundService
{
    private readonly SemaphoreSlim _lock = new(1);
    private string _last = "";

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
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
                    logger.LogError(e, "The APIs of the server were not read; the next try is in a minute.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var rows = await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Apis.AsNoTracking()
                .OrderBy(a => a.Name).ToListAsync(cancellationToken);
            var now = string.Join('\n', rows.Select(r => r.Name + " " + r.Value));
            if (now == _last)
                return;

            var saved = rows.ToDictionary(r => r.Name, r => Read(r.Value), StringComparer.Ordinal);
            var all = options.Apis
                .Select(a => saved.TryGetValue(a.Name, out var row) && row.Mode is not null ? Copy(a, row.Mode) : a)
                .ToList();
            // The code comes first: its names may have been taken in the panel before.
            foreach (var (name, row) in saved)
                if (all.All(a => a.Name != name) && row.Scopes.Length > 0
                    && !row.Scopes.Any(s => all.Any(a => a.Scopes.Contains(s.Name))))
                    all.Add(Create(name, row));
            options.Current = all;
            _last = now;
            keys.Reconfigure();
        }
        finally
        {
            _lock.Release();
        }
    }

    public static StoredApi Read(string json) => JsonSerializer.Deserialize<StoredApi>(json) ?? new StoredApi();

    private static ServerApi Copy(ServerApi api, PermissionMode? mode)
    {
        var copy = new ServerApi(api.Name)
        {
            Scopes = api.Scopes,
            Title = api.Title,
            Permissions = api.Permissions,
            PermissionMode = mode,
            AccessTokenLifetime = api.AccessTokenLifetime,
        };
        foreach (var (name, text) in api.Descriptions)
            copy.Descriptions[name] = text;
        return copy;
    }

    private static ServerApi Create(string name, StoredApi row)
    {
        var api = new ServerApi(name)
        {
            Scopes = [.. row.Scopes.Select(s => s.Name)],
            Title = row.Title,
            Permissions = row.Permissions,
            PermissionMode = row.Mode,
            AccessTokenLifetime = row.Minutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
        };
        foreach (var scope in row.Scopes)
            if (!string.IsNullOrEmpty(scope.Description))
                api.Descriptions[scope.Name] = scope.Description;
        return api;
    }
}

/// <summary>An API of the panel in the database; of one from the code, only the mode.</summary>
internal sealed record StoredApi
{
    public string? Title { get; init; }

    public Settings.ApiScope[] Scopes { get; init; } = [];

    public string[] Permissions { get; init; } = [];

    public PermissionMode? Mode { get; init; }

    public int? Minutes { get; init; }
}
