using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.Groups;

/// <summary>
/// What the administrator of a group may see and do: the members of the group and of the groups below it. They change
/// neither their own membership nor that of another administrator of a group, and nobody's in a locked group.
/// </summary>
internal interface IGroupAdmin
{
    Task<bool> IsAdminAsync(string userId, CancellationToken cancellationToken);

    Task<ManagedGroup[]> GetGroupsAsync(string userId, CancellationToken cancellationToken);

    /// <param name="groupId">One of the groups, without those below; every group without it.</param>
    Task<ManagedMemberPage> GetMembersAsync(
        string userId, Guid? groupId, string? search, int page, int pageSize, CancellationToken cancellationToken);

    /// <param name="name">The whole user name or email: administrators of groups do not browse the accounts.</param>
    Task AddAsync(string userId, Guid groupId, string name, CancellationToken cancellationToken);

    Task RemoveAsync(string userId, Guid groupId, string memberId, CancellationToken cancellationToken);

    Task MoveAsync(string userId, Guid from, Guid to, string memberId, CancellationToken cancellationToken);
}

/// <param name="ParentId">The group above, when it is managed too.</param>
/// <param name="Path">The names from the highest managed group.</param>
/// <param name="Locked">
/// Its roles, or those of a group above, give every permission or one over users, roles and permissions, or open the
/// panel: only full administrators change it.
/// </param>
internal sealed record ManagedGroup(Guid Id, Guid? ParentId, string Name, string Path, bool Locked);

/// <param name="CanChange">Not the administrator themselves, another administrator or a member of a locked group.</param>
internal sealed record ManagedMember(
    string Id, string? UserName, string? Email, Guid GroupId, string Group, bool Admin, bool CanChange);

internal sealed record ManagedMemberPage(ManagedMember[] Items, int Total);

/// <summary>Permissions over users, roles and permissions, such as the one to change things in the panel.</summary>
internal interface IAdminPermissions
{
    Task<AdminAccess> GetAsync();
}

/// <param name="Permissions">Permissions over users, roles and permissions.</param>
/// <param name="Roles">Roles that are enough for the same, such as one the panel requires by name.</param>
internal sealed record AdminAccess(IReadOnlyCollection<string> Permissions, IReadOnlyCollection<string> Roles);

internal sealed class GroupAdmin<TUser, TRole, TKey>(
    IServiceProvider services, IGroupDirectory groups, AuthWayOptions options) : IGroupAdmin
    where TUser : IdentityUser<TKey>
    where TRole : IdentityRole<TKey>
    where TKey : IEquatable<TKey>
{
    private const int MaxPageSize = 200;
    private const int ChunkSize = 500;

    private readonly AuthWayDbContext<TKey>? _context = services.GetService<AuthWayDbContext<TKey>>();
    private readonly UserManager<TUser> _users = services.GetRequiredService<UserManager<TUser>>();
    private readonly RoleManager<TRole>? _roles = services.GetService<RoleManager<TRole>>();

    private AuthWayDbContext<TKey> Context => _context ?? throw DirectoryException.NoDatabase();

    public async Task<bool> IsAdminAsync(string userId, CancellationToken cancellationToken) =>
        _context is not null && Keys<TKey>.TryParse(userId, out var key)
        && await _context.GroupMembers.AnyAsync(m => m.UserId.Equals(key) && m.IsAdmin, cancellationToken);

    public async Task<ManagedGroup[]> GetGroupsAsync(string userId, CancellationToken cancellationToken)
    {
        if (!Keys<TKey>.TryParse(userId, out var key))
            return [];
        var own = await Context.GroupMembers.Where(m => m.UserId.Equals(key) && m.IsAdmin)
            .Join(Context.Groups, m => m.GroupId, g => g.Id, (_, g) => g.Id)
            .ToListAsync(cancellationToken);
        if (own.Count == 0)
            return [];

        var all = await Context.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, cancellationToken);
        var locking = await LockingAsync(cancellationToken);
        return all.Values
            .Select(g => (Group: g, Chain: GroupPaths.Ids(g.Path)))
            .Where(g => g.Chain.Any(own.Contains))
            .Select(g =>
            {
                var below = g.Chain.SkipWhile(id => !own.Contains(id)).ToArray();
                return new ManagedGroup(
                    g.Group.Id,
                    below.Length > 1 ? g.Group.ParentId : null,
                    g.Group.Name,
                    string.Join(" > ", below.Select(id => all.GetValueOrDefault(id)?.Name ?? "?")),
                    g.Chain.Any(locking.Contains));
            })
            .OrderBy(g => g.Path, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public async Task<ManagedMemberPage> GetMembersAsync(
        string userId, Guid? groupId, string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        var managed = (await GetGroupsAsync(userId, cancellationToken)).ToDictionary(g => g.Id);
        if (groupId is { } one)
            managed = new() { [one] = Managed(managed, one) };
        var ids = managed.Keys.ToList();
        var members = await Context.GroupMembers.AsNoTracking().Where(m => ids.Contains(m.GroupId)).ToListAsync(cancellationToken);
        var users = await UsersAsync([.. members.Select(m => m.UserId).Distinct()], cancellationToken);
        var memberIds = members.Select(m => m.UserId).Distinct().ToList();
        var admins = (await Context.GroupMembers.AsNoTracking()
            .Where(m => m.IsAdmin && memberIds.Contains(m.UserId)).Select(m => m.UserId).ToListAsync(cancellationToken)).ToHashSet();

        // The users are in another context, so the search and the order are made here.
        var found = members
            .Select(m => (Member: m, User: users.GetValueOrDefault(m.UserId)))
            .Where(m => string.IsNullOrWhiteSpace(search) || Matches(m.User, search.Trim()))
            .OrderBy(m => m.User?.UserName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(m => managed[m.Member.GroupId].Path, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        return new ManagedMemberPage(
            [
                .. found.Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize).Select(m =>
                {
                    var id = Keys<TKey>.Format(m.Member.UserId);
                    var group = managed[m.Member.GroupId];
                    return new ManagedMember(
                        id, m.User?.UserName, m.User?.Email, group.Id, group.Name, m.Member.IsAdmin,
                        !group.Locked && !admins.Contains(m.Member.UserId) && !IsSelf(userId, id));
                }),
            ],
            found.Count);
    }

    public async Task AddAsync(string userId, Guid groupId, string name, CancellationToken cancellationToken)
    {
        await CheckGroupAsync(userId, groupId, cancellationToken);
        var user = await FindUserAsync(name.Trim());
        var id = Keys<TKey>.Format(user.Id);
        if (IsSelf(userId, id))
            throw OwnMembership();
        await groups.SetMemberAsync(groupId, id, true, cancellationToken);
    }

    public async Task RemoveAsync(string userId, Guid groupId, string memberId, CancellationToken cancellationToken)
    {
        await CheckGroupAsync(userId, groupId, cancellationToken);
        await CheckMemberAsync(userId, groupId, memberId, cancellationToken);
        await groups.SetMemberAsync(groupId, memberId, false, cancellationToken);
    }

    public async Task MoveAsync(string userId, Guid from, Guid to, string memberId, CancellationToken cancellationToken)
    {
        await CheckGroupAsync(userId, from, cancellationToken);
        await CheckGroupAsync(userId, to, cancellationToken);
        await CheckMemberAsync(userId, from, memberId, cancellationToken);
        if (from == to)
            return;
        // The new group first: when the rest fails, the user stays in both rather than losing both.
        await groups.SetMemberAsync(to, memberId, true, cancellationToken);
        await groups.SetMemberAsync(from, memberId, false, cancellationToken);
    }

    private async Task CheckGroupAsync(string userId, Guid groupId, CancellationToken cancellationToken)
    {
        if (Managed((await GetGroupsAsync(userId, cancellationToken)).ToDictionary(g => g.Id), groupId).Locked)
            throw new DirectoryException(
                DirectoryError.Conflict,
                "The roles of this group give every permission, one over users, roles and permissions, or access to the panel. Only a full administrator changes its members.");
    }

    private async Task CheckMemberAsync(string userId, Guid groupId, string memberId, CancellationToken cancellationToken)
    {
        if (!Keys<TKey>.TryParse(memberId, out var key)
            || await Context.GroupMembers.AsNoTracking()
                .FirstOrDefaultAsync(m => m.GroupId == groupId && m.UserId.Equals(key), cancellationToken) is not { } member)
            throw DirectoryException.NotFound($"The user {memberId} is not a member of the group.");
        if (IsSelf(userId, Keys<TKey>.Format(key)))
            throw OwnMembership();
        // An administrator of any group, also of one above: otherwise the one below could push them out.
        if (member.IsAdmin || await Context.GroupMembers.AnyAsync(m => m.UserId.Equals(key) && m.IsAdmin, cancellationToken))
            throw new DirectoryException(DirectoryError.Conflict, "Only a full administrator changes the administrators of groups.");
    }

    /// <summary>
    /// The groups whose own roles give every permission or one over users, roles and permissions, or open the panel by
    /// name: with a second account in such a group an administrator of a group would have more than they were given.
    /// </summary>
    private async Task<HashSet<Guid>> LockingAsync(CancellationToken cancellationToken)
    {
        var locking = new HashSet<Guid>();
        if (_roles is null)
            return locking;
        var found = new List<AdminAccess>();
        foreach (var source in services.GetServices<IAdminPermissions>())
            found.Add(await source.GetAsync());
        var roles = new List<TKey>();
        foreach (var name in options.RolesWithAllPermissions.Concat(found.SelectMany(f => f.Roles)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (await _roles.FindByNameAsync(name) is { } role)
                roles.Add(role.Id);

        var admin = new HashSet<string>(found.SelectMany(f => f.Permissions), PermissionNames.Comparer);
        if (options.ImpersonationPermission is { } impersonation)
            admin.Add(impersonation);
        if (admin.Count > 0)
            roles.AddRange((await Context.RolePermissions.AsNoTracking().Select(p => new { p.RoleId, p.Permission }).ToListAsync(cancellationToken))
                .Where(p => admin.Contains(p.Permission))
                .Select(p => p.RoleId));

        locking.UnionWith(await Context.GroupRoles.Where(r => roles.Contains(r.RoleId)).Select(r => r.GroupId).ToListAsync(cancellationToken));
        return locking;
    }

    private async Task<Dictionary<TKey, TUser>> UsersAsync(TKey[] keys, CancellationToken cancellationToken)
    {
        var found = new Dictionary<TKey, TUser>();
        if (_users.SupportsQueryableUsers && _users.Users is IAsyncEnumerable<TUser>)
        {
            foreach (var chunk in keys.Chunk(ChunkSize))
                foreach (var user in await _users.Users.AsNoTracking().Where(u => chunk.Contains(u.Id)).ToListAsync(cancellationToken))
                    found[user.Id] = user;
            return found;
        }
        foreach (var key in keys)
            if (await _users.FindByIdAsync(Keys<TKey>.Format(key)) is { } user)
                found[key] = user;
        return found;
    }

    private async Task<TUser> FindUserAsync(string name)
    {
        if (name.Length > 0 && await _users.FindByNameAsync(name) is { } byName)
            return byName;
        if (name.Contains('@') && _users.SupportsUserEmail)
        {
            // Two accounts may have the same address, and an address that is not confirmed may be someone else's.
            TUser? byEmail = null;
            try
            {
                byEmail = await _users.FindByEmailAsync(name);
            }
            catch (InvalidOperationException)
            {
            }
            if (byEmail is not null && await _users.IsEmailConfirmedAsync(byEmail))
                return byEmail;
        }
        throw DirectoryException.NotFound("There is no account with this user name or confirmed email.");
    }

    private static ManagedGroup Managed(Dictionary<Guid, ManagedGroup> managed, Guid id) =>
        // The same answer for a group of someone else and for none.
        managed.GetValueOrDefault(id) ?? throw DirectoryException.NotFound($"The group {id} does not exist.");

    private static bool Matches(TUser? user, string search) =>
        user?.UserName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) is true
        || user?.Email?.Contains(search, StringComparison.CurrentCultureIgnoreCase) is true;

    private static bool IsSelf(string userId, string id) => Keys<TKey>.TryParse(userId, out var key) && Keys<TKey>.Format(key) == id;

    private static DirectoryException OwnMembership() =>
        new(DirectoryError.Conflict, "You cannot change your own membership. Ask a full administrator.");
}
