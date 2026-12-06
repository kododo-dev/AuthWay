using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;

namespace Kododo.AuthWay.Authorization;

/// <summary>What a user may do and why: the roles with where they come from, and the permissions of each role.</summary>
internal sealed class UserAccess
{
    public static readonly UserAccess None = new([], []);

    private readonly HashSet<string> _names;

    public UserAccess(RoleGrant[] roles, PermissionGrant[] permissions)
    {
        Roles = roles;
        Permissions = permissions;
        HasAllPermissions = roles.Any(r => r.AllPermissions);
        GroupRoles = roles.Where(r => r.GroupId is not null).Select(r => r.Role).Distinct(StringComparer.Ordinal).ToArray();
        _names = permissions.Select(p => p.Permission).ToHashSet(PermissionNames.Comparer);
    }

    /// <summary>One entry for each way the user has a role: directly, and for each group.</summary>
    public RoleGrant[] Roles { get; }

    /// <summary>One entry for each role that gives a permission; none for the roles with all permissions.</summary>
    public PermissionGrant[] Permissions { get; }

    public bool HasAllPermissions { get; }

    /// <summary>The names of the roles from groups.</summary>
    public string[] GroupRoles { get; }

    public bool Has(string permission) => HasAllPermissions || _names.Contains(permission);
}

/// <param name="GroupId">The group that gives the role, which may be above the user's own; <c>null</c> for a role of the user.</param>
/// <param name="Group">The names from the top of the tree to the group the user is a member of.</param>
internal sealed record RoleGrant(string Role, Guid? GroupId, string? Group, bool AllPermissions);

internal sealed record PermissionGrant(string Permission, string Role);

/// <summary>
/// The access of users, kept for <see cref="AuthWayOptions.AccessCacheDuration"/> and forgotten when anything about
/// roles, groups or permissions changes through AuthWay.
/// </summary>
internal sealed class AccessCache(AuthWayOptions options) : IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 10_000 });
    private long _generation;

    public async Task<UserAccess> GetAsync(string userId, Func<Task<UserAccess>> load)
    {
        if (options.AccessCacheDuration == TimeSpan.Zero)
            return await load();

        // A load that began before a change is stored under the old generation, where nobody looks any more.
        var key = (Interlocked.Read(ref _generation), userId);
        if (_cache.TryGetValue(key, out UserAccess? cached))
            return cached!;

        var access = await load();
        _cache.Set(key, access, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = options.AccessCacheDuration,
        });
        return access;
    }

    public void Invalidate()
    {
        Interlocked.Increment(ref _generation);
        _cache.Clear();
    }

    /// <summary>
    /// The names of roles deleted or renamed, for cookies made before AuthWay noted their roles of the role store
    /// (<see cref="StoreRoles"/>): these keep the names until Identity reads the user again. Only in the memory of this
    /// instance and until it stops: other instances, and this one after a restart, leave such a role in the cookie until
    /// the security stamp validator refreshes it (<c>SecurityStampValidatorOptions.ValidationInterval</c>).
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _retired = new(StringComparer.Ordinal);

    public void Retire(string roleName)
    {
        if (roleName.Length > 0)
            _retired[roleName] = 0;
    }

    public bool WasRole(string roleName) => _retired.ContainsKey(roleName);

    public void Dispose() => _cache.Dispose();
}
