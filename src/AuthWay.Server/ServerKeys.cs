using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;
using OpenIddict.Validation;

namespace Kododo.AuthWay.Server;

/// <summary>
/// The keys of the server, in the database, the private ones protected with data protection. The next key is published
/// two days before it is used, and an old one is kept as long as a token made with it may live.
/// </summary>
/// <remarks>
/// They are certificates because the engine chooses among those by itself: not one from the future, and of the others
/// the one that expires last.
/// </remarks>
internal sealed class ServerKeys(
    IServiceScopeFactory scopes, IDataProtectionProvider protection, ServerOptions options, TimeProvider time)
    : IConfigureOptions<OpenIddictServerOptions>,
        IOptionsChangeTokenSource<OpenIddictServerOptions>,
        IOptionsChangeTokenSource<OpenIddictValidationOptions>
{
    private const string Sign = "sign";
    private const string Encrypt = "encrypt";

    private static readonly TimeSpan Publish = TimeSpan.FromDays(2);

    /// <summary>Other instances look for new keys every hour.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromHours(2);

    private volatile Loaded? _loaded;
    private CancellationTokenSource _change = new();

    private IDataProtector Protector => protection.CreateProtector("Kododo.AuthWay.Server.Keys", "v1");

    string? IOptionsChangeTokenSource<OpenIddictServerOptions>.Name => Options.DefaultName;

    string? IOptionsChangeTokenSource<OpenIddictValidationOptions>.Name => Options.DefaultName;

    public IChangeToken GetChangeToken() => new CancellationChangeToken(_change.Token);

    public void Configure(OpenIddictServerOptions server)
    {
        var loaded = _loaded ?? throw new InvalidOperationException("The keys of AuthWay's server are read when the application starts.");
        server.Scopes.UnionWith(options.Current.SelectMany(a => a.Scopes));
        foreach (var key in loaded.Sign)
            server.SigningCredentials.Add(new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
        foreach (var key in loaded.Encrypt)
            server.EncryptionCredentials.Add(new EncryptingCredentials(
                key, SecurityAlgorithms.RsaOAEP, SecurityAlgorithms.Aes256CbcHmacSha512));
    }

    /// <summary>Adds and deletes keys as their time comes, and reads those of other instances.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>();
        var sign = await RefreshAsync(db, Sign, cancellationToken);
        var encrypt = await RefreshAsync(db, Encrypt, cancellationToken);
        _loaded = new Loaded(sign, encrypt);

        // Also when nothing changed: the engine chooses the key only when it reads its options.
        Reconfigure();
    }

    /// <summary>The engine reads its options again.</summary>
    public void Reconfigure() => Interlocked.Exchange(ref _change, new CancellationTokenSource()).Cancel();

    public async Task<KeyList> ListAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var keys = await scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>().Keys.AsNoTracking()
            .Where(k => k.Use == Sign).OrderBy(k => k.Number)
            .Select(k => new { k.Number, k.ActivatesAt }).ToListAsync(cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        var result = new List<KeyInfo>();
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            DateTime? next = i + 1 < keys.Count ? keys[i + 1].ActivatesAt : null;
            var state = key.ActivatesAt > now ? "next" : next <= now ? "old" : "used";
            var ends = state == "old" ? next + options.LongestToken + Margin : next ?? key.ActivatesAt + options.KeyLifetime;
            result.Insert(0, new KeyInfo(key.Number, Offset(key.ActivatesAt), state, ends is { } end ? Offset(end) : null));
        }
        return new KeyList(result, (int)options.KeyLifetime.TotalDays, (int)Publish.TotalDays);

        static DateTimeOffset Offset(DateTime utc) => new(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    }

    /// <summary>Adds the next keys before their time. They are published first, so that everybody knows them in time.</summary>
    /// <returns><c>false</c> when there are ones that wait.</returns>
    public async Task<bool> CreateNextAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthWayServerDbContext>();
        var activates = time.GetUtcNow().UtcDateTime + Publish;
        foreach (var use in new[] { Sign, Encrypt })
        {
            var last = await db.Keys.AsNoTracking().Where(k => k.Use == use).OrderByDescending(k => k.Number).FirstAsync(cancellationToken);
            if (last.ActivatesAt > time.GetUtcNow().UtcDateTime)
                return false;
            db.Keys.Add(Create(use, last.Number + 1, activates));
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return false;
        }
        await RefreshAsync(cancellationToken);
        return true;
    }

    private async Task<SecurityKey[]> RefreshAsync(AuthWayServerDbContext db, string use, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var keys = await ReadAsync();
        var last = keys.LastOrDefault();
        if (last is null || last.ActivatesAt + options.KeyLifetime - Publish <= now)
        {
            // The first one is needed at once, the next ones are published first.
            var activates = last is null ? now : Later(last.ActivatesAt + options.KeyLifetime, now + Publish);
            db.Keys.Add(Create(use, (last?.Number ?? 0) + 1, activates));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Another instance was first.
                db.ChangeTracker.Clear();
            }
            keys = await ReadAsync();
            if (keys.Count == 0)
                throw new InvalidOperationException("The keys of AuthWay's server cannot be saved.");
        }

        for (var i = 0; i < keys.Count - 1; i++)
        {
            var old = keys[i];
            var replaced = keys[i + 1].ActivatesAt;
            if (replaced + options.LongestToken + Margin <= now)
                await db.Keys.Where(k => k.Use == use && k.Number == old.Number).ExecuteDeleteAsync(cancellationToken);
        }
        return [.. (await ReadAsync()).Select(Read)];

        Task<List<DbServerKey>> ReadAsync() =>
            db.Keys.AsNoTracking().Where(k => k.Use == use).OrderBy(k => k.Number).ToListAsync(cancellationToken);
    }

    private DbServerKey Create(string use, int number, DateTime activates)
    {
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest($"CN=AuthWay {use} {number}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        // The clocks of the instances may differ. A later key also expires later, so the engine prefers it.
        using var certificate = request.CreateSelfSigned(
            new DateTimeOffset(activates, TimeSpan.Zero) - TimeSpan.FromMinutes(5),
            new DateTimeOffset(activates, TimeSpan.Zero).AddYears(10));
        return new DbServerKey
        {
            Use = use,
            Number = number,
            ActivatesAt = activates,
            Certificate = certificate.RawData,
            PrivateKey = Protector.Protect(rsa.ExportPkcs8PrivateKey()),
        };
    }

    private SecurityKey Read(DbServerKey key)
    {
        byte[] bytes;
        try
        {
            bytes = Protector.Unprotect(key.PrivateKey);
        }
        catch (CryptographicException e)
        {
            throw new InvalidOperationException(
                "The keys of AuthWay's server cannot be read, because the data protection keys of the application are "
                + "different now. Keep them outside the application, shared by all instances. If they are lost, delete the "
                + "rows of authway.ServerKeys; everybody has to sign in again.", e);
        }
        using var rsa = RSA.Create();
        rsa.ImportPkcs8PrivateKey(bytes, out _);
        CryptographicOperations.ZeroMemory(bytes);
        using var certificate = X509CertificateLoader.LoadCertificate(key.Certificate);
        return new X509SecurityKey(certificate.CopyWithPrivateKey(rsa));
    }

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    private sealed record Loaded(SecurityKey[] Sign, SecurityKey[] Encrypt);
}
