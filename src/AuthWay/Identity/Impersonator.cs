using System.Globalization;
using System.Security.Claims;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Sessions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kododo.AuthWay.Identity;

internal interface IImpersonator
{
    Task<bool> IsAllowedAsync(CancellationToken cancellationToken);

    /// <summary>Signs the current user in as another; from the next request on.</summary>
    Task StartAsync(string userId, string reason, string? returnUrl, CancellationToken cancellationToken);

    /// <summary>Signs the administrator back in. Where to go then, or <c>null</c> when nobody is signed in any more.</summary>
    Task<string?> EndAsync();

    /// <summary>
    /// The principal of the ticket with the administrator added, or <c>null</c> when the time is over or the
    /// administrator may no longer act as others.
    /// </summary>
    Task<ClaimsPrincipal?> CheckAsync(ClaimsPrincipal principal, AuthenticationProperties properties);
}

/// <summary>
/// What the cookie's ticket says about the administrator. In the properties, not in the claims: Identity makes the
/// claims anew when it checks the security stamp, and keeps the properties.
/// </summary>
internal static class ImpersonationTicket
{
    public const string Actor = ".authway.actor";
    public const string ActorName = ".authway.actor_name";
    public const string Stamp = ".authway.actor_stamp";
    public const string Ends = ".authway.ends";
    public const string ReturnUrl = ".authway.return";
    public const string Persistent = ".authway.actor_persistent";
    public const string Expires = ".authway.actor_expires";
    public const string Method = ".authway.actor_method";
    public const string Amr = ".authway.actor_amr";
    public const string SignedIn = ".authway.actor_signed_in";

    private static readonly object EndingKey = new();
    private static readonly object ReadKey = new();

    public static bool Is(AuthenticationProperties? properties) => properties?.Items.ContainsKey(Actor) is true;

    /// <summary>The sign-in or sign-out that goes on is the way back.</summary>
    public static bool IsEnding(HttpContext context) => context.Items.ContainsKey(EndingKey);

    /// <summary>The request changes nothing, whatever its method.</summary>
    public static bool IsRead(HttpContext context) => context.Items.ContainsKey(ReadKey);

    public static void SetRead(HttpContext context) => context.Items[ReadKey] = true;

    public static void SetEnding(HttpContext context) => context.Items[EndingKey] = true;
}

internal sealed class Impersonator<TUser, TKey>(
    UserManager<TUser> users,
    IServiceProvider services,
    IHttpContextAccessor http,
    IAccessReader access,
    ISecurityEvents events,
    AuthWayOptions options,
    ILogger<Impersonator<TUser, TKey>> logger) : IImpersonator
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    internal static readonly TimeSpan Time = TimeSpan.FromMinutes(30);

    private static readonly string Scheme = IdentityConstants.ApplicationScheme;

    private SignInManager<TUser>? SignIn => services.GetService<SignInManager<TUser>>();

    private HttpContext Context => http.HttpContext ?? throw new InvalidOperationException("There is no request.");

    public async Task<bool> IsAllowedAsync(CancellationToken cancellationToken) =>
        await FindActorAsync() is { } actor && await MayAsync(actor.Id, cancellationToken);

    public async Task StartAsync(string userId, string reason, string? returnUrl, CancellationToken cancellationToken)
    {
        reason = reason.Trim();
        if (reason.Length is 0 or > 500)
            throw DirectoryException.Invalid("reason", "Say why, in up to 500 characters.");
        if (await FindActorAsync() is not { } actor || !await MayAsync(actor.Id, cancellationToken))
            throw new DirectoryException(DirectoryError.Conflict, "You may not act as other users.");
        if (!Keys<TKey>.TryParse(userId, out _) || await users.FindByIdAsync(userId) is not { } user)
            throw DirectoryException.NotFound("The user does not exist.");
        if (user.Id.Equals(actor.Id))
            throw new DirectoryException(DirectoryError.Conflict, "This is your own account.");
        if (!await CanSignInAsync(user))
            throw new DirectoryException(DirectoryError.Conflict, "This user cannot sign in, so nobody can act as them.");
        await RequireNoMoreAccessAsync(actor.Id, user.Id, cancellationToken);

        var ticket = (await Context.AuthenticateAsync(Scheme)).Properties!;
        var ends = DateTimeOffset.UtcNow + Time;
        var properties = new AuthenticationProperties { ExpiresUtc = ends, AllowRefresh = false, IsPersistent = false };
        var items = properties.Items;
        items[ImpersonationTicket.Actor] = Keys<TKey>.Format(actor.Id);
        items[ImpersonationTicket.ActorName] = actor.UserName;
        items[ImpersonationTicket.Stamp] = await StampAsync(actor);
        items[ImpersonationTicket.Ends] = Write(ends);
        items[ImpersonationTicket.ReturnUrl] = IsLocal(returnUrl) ? returnUrl : null;
        items[SessionId.Actor] = SessionId.Of(ticket);
        items[ImpersonationTicket.Persistent] = ticket.IsPersistent ? "1" : null;
        items[ImpersonationTicket.Expires] = Write(ticket.ExpiresUtc);
        items[ImpersonationTicket.Method] = Context.User.FindFirst(ClaimTypes.AuthenticationMethod)?.Value;
        items[ImpersonationTicket.Amr] = Context.User.FindFirst("amr")?.Value;
        // When the administrator last proved who they are: acting as someone, and coming back, is no sign-in.
        var signedIn = Write(Events.SignInTime.Of(ticket) ?? DateTimeOffset.UnixEpoch);
        items[ImpersonationTicket.SignedIn] = signedIn;
        items[Events.SignInTime.Key] = signedIn;

        await Context.SignInAsync(Scheme, await SignIn!.CreateUserPrincipalAsync(user), properties);
        await events.RecordAsync(
            new SecurityEvent(
                SecurityEventTypes.ImpersonationStarted, Keys<TKey>.Format(user.Id), user.UserName,
                new Dictionary<string, string?> { ["reason"] = reason }),
            cancellationToken);
        if (services.GetService<IAccountLinks>() is { CanNotify: true } links)
        {
            try
            {
                await links.NotifyImpersonationAsync(Keys<TKey>.Format(user.Id), actor.UserName, ends);
            }
            catch (Exception e)
            {
                logger.LogError(e, "The user {User} was not told that {Actor} acts as them.", userId, actor.UserName);
            }
        }
    }

    public async Task<string?> EndAsync()
    {
        var result = await Context.AuthenticateAsync(Scheme);
        if (!result.Succeeded || !ImpersonationTicket.Is(result.Properties))
            return null;
        var items = result.Properties!.Items;
        var impersonated = access.FindUser(result.Principal);
        await events.RecordAsync(new SecurityEvent(
            SecurityEventTypes.ImpersonationEnded, impersonated?.UserId, impersonated?.Identity.Name));

        // That the administrator may come back was checked with the ticket, above.
        var actor = await users.FindByIdAsync(items[ImpersonationTicket.Actor]!);
        var expires = Read(items, ImpersonationTicket.Expires);
        ImpersonationTicket.SetEnding(Context);
        if (actor is null || expires < DateTimeOffset.UtcNow)
        {
            await Context.SignOutAsync(Scheme);
            return null;
        }

        var principal = await SignIn!.CreateUserPrincipalAsync(actor);
        var identity = (ClaimsIdentity)principal.Identity!;
        if (Text(items, ImpersonationTicket.Method) is { Length: > 0 } method)
            identity.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, method));
        if (Text(items, ImpersonationTicket.Amr) is { Length: > 0 } amr)
            identity.AddClaim(new Claim("amr", amr));
        // As long as before: going there and back must not make the session longer.
        await Context.SignInAsync(Scheme, principal, new AuthenticationProperties
        {
            ExpiresUtc = expires,
            IsPersistent = Text(items, ImpersonationTicket.Persistent) == "1",
            Items =
            {
                [SessionId.Key] = Text(items, SessionId.Actor),
                // Not now, which a new ticket would get.
                [Events.SignInTime.Key] = Text(items, ImpersonationTicket.SignedIn) ?? Write(DateTimeOffset.UnixEpoch),
            },
        });
        return Text(items, ImpersonationTicket.ReturnUrl) is { } url && IsLocal(url) ? url : $"{Context.Request.PathBase}/";
    }

    public async Task<ClaimsPrincipal?> CheckAsync(ClaimsPrincipal principal, AuthenticationProperties properties)
    {
        var items = properties.Items;
        if (SignIn is null
            || Read(items, ImpersonationTicket.Ends) is not { } ends || ends <= DateTimeOffset.UtcNow
            || Text(items, ImpersonationTicket.Actor) is not { } actorId
            || await users.FindByIdAsync(actorId) is not { } actor
            || await StampAsync(actor) != Text(items, ImpersonationTicket.Stamp)
            || !await CanSignInAsync(actor)
            || !await MayAsync(actor.Id, default))
            return null;

        var copy = principal.Clone();
        if (access.FindUser(copy) is not { } found)
            return null;
        found.Identity.AddClaim(new Claim(ImpersonationExtensions.ActorIdClaim, actorId));
        if (Text(items, ImpersonationTicket.ActorName) is { } name)
            found.Identity.AddClaim(new Claim(ImpersonationExtensions.ActorNameClaim, name));
        found.Identity.AddClaim(new Claim(ImpersonationExtensions.EndsClaim, Write(ends)!));
        return copy;
    }

    /// <summary>The user of the current request, in person and with Identity's cookie.</summary>
    private async Task<TUser?> FindActorAsync()
    {
        if (options.ImpersonationPermission is null || SignIn is null || services.GetService<IAccountLinks>() is null
            || http.HttpContext is not { } context
            || access.FindUser(context.User) is not { } found || context.GetImpersonation() is not null
            || await context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(Scheme) is null)
            return null;
        var cookie = await context.AuthenticateAsync(Scheme);
        return cookie.Succeeded && access.FindUser(cookie.Principal)?.UserId == found.UserId
            ? await users.FindByIdAsync(found.UserId)
            : null;
    }

    private async Task<bool> MayAsync(TKey id, CancellationToken cancellationToken) =>
        options.ImpersonationPermission is { } permission
        && (await access.GetAsync(Keys<TKey>.Format(id), cancellationToken)).Has(permission);

    /// <summary>
    /// Acting as someone must not be a way to get more permissions, nor roles: the application may check those by name.
    /// Roles from groups count, as they are added to the signed-in user.
    /// </summary>
    private async Task RequireNoMoreAccessAsync(TKey actor, TKey user, CancellationToken cancellationToken)
    {
        var mine = await access.LoadAsync(Keys<TKey>.Format(actor), cancellationToken);
        if (mine.HasAllPermissions)
            return;
        var theirs = await access.LoadAsync(Keys<TKey>.Format(user), cancellationToken);
        if (theirs.HasAllPermissions || theirs.Permissions.Any(p => !mine.Has(p.Permission)))
            throw new DirectoryException(DirectoryError.Conflict, "This user has permissions you do not have.");
        var roles = mine.Roles.Select(r => r.Role).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (theirs.Roles.Any(r => !roles.Contains(r.Role)))
            throw new DirectoryException(DirectoryError.Conflict, "This user has roles you do not have.");
    }

    private async Task<bool> CanSignInAsync(TUser user) =>
        await SignIn!.CanSignInAsync(user) && !(users.SupportsUserLockout && await users.IsLockedOutAsync(user));

    private async Task<string> StampAsync(TUser user) =>
        users.SupportsUserSecurityStamp ? await users.GetSecurityStampAsync(user) : "";

    private static string? Text(IDictionary<string, string?> items, string key) => items.TryGetValue(key, out var value) ? value : null;

    private static DateTimeOffset? Read(IDictionary<string, string?> items, string key) =>
        long.TryParse(Text(items, key), CultureInfo.InvariantCulture, out var value) ? DateTimeOffset.FromUnixTimeSeconds(value) : null;

    private static string? Write(DateTimeOffset? time) => time?.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    private static bool IsLocal(string? url) =>
        url is ['/', ..] && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)
        && !url.Any(char.IsControl);
}

/// <summary>Records what an administrator does as another user: every request that may change something.</summary>
internal sealed class ImpersonationRecorder : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, following) =>
        {
            try
            {
                await following(context);
            }
            finally
            {
                await RecordAsync(context);
            }
        });
        next(app);
    };

    private static async Task RecordAsync(HttpContext context)
    {
        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)
            || ImpersonationTicket.IsEnding(context) || ImpersonationTicket.IsRead(context) || context.GetImpersonation() is null
            || context.RequestServices.GetRequiredService<IAccessReader>().FindUser(context.User) is not { } user)
            return;
        await context.RequestServices.GetRequiredService<ISecurityEvents>().RecordAsync(new SecurityEvent(
            SecurityEventTypes.ImpersonationAction, user.UserId, user.Identity.Name,
            new Dictionary<string, string?>
            {
                ["request"] = $"{method} {context.Request.PathBase}{context.Request.Path}",
                ["status"] = context.Response.StatusCode.ToString(CultureInfo.InvariantCulture),
            }));
    }
}
