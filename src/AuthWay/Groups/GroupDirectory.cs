using System.Data;
using System.Data.Common;
using Kododo.AuthWay.Authorization;
using Kododo.AuthWay.Data;
using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.Groups;

internal interface IGroupDirectory
{
    /// <summary>Every group, ordered by name; the tree is in the parent ids.</summary>
    Task<GroupSummary[]> GetAllAsync(CancellationToken cancellationToken);

    Task<GroupMemberPage> GetMembersAsync(Guid id, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>The groups the user is a member of, without the groups above them.</summary>
    Task<Guid[]> GetGroupsOfUserAsync(string userId, CancellationToken cancellationToken);

    Task<Guid> CreateAsync(string name, string? description, Guid? parentId, CancellationToken cancellationToken);

    Task UpdateAsync(Guid id, string name, string? description, CancellationToken cancellationToken);

    /// <summary>Moves the group with everything below it; to the top of the tree without a parent.</summary>
    Task MoveAsync(Guid id, Guid? parentId, CancellationToken cancellationToken);

    /// <summary>Deletes the group; the groups below it are deleted too, or move up to its parent.</summary>
    Task DeleteAsync(Guid id, bool deleteChildren, CancellationToken cancellationToken);

    Task SetMemberAsync(Guid id, string userId, bool member, CancellationToken cancellationToken);

    Task SetAdminAsync(Guid id, string userId, bool admin, CancellationToken cancellationToken);

    Task SetRolesAsync(Guid id, string[] roles, CancellationToken cancellationToken);
}

/// <param name="Members">The members of the group itself, without those of the groups below.</param>
/// <param name="Roles">The roles of the group itself, without those of the groups above.</param>
internal sealed record GroupSummary(
    Guid Id, Guid? ParentId, string Name, string? Description, int Members, string[] Roles);

internal sealed record GroupMember(string Id, string? UserName, string? Email, bool Admin);

internal sealed record GroupMemberPage(GroupMember[] Items, int Total);

internal sealed class GroupDirectory<TUser, TRole, TKey>(
    IServiceProvider services,
    AccessCache cache,
    AuthWayOptions options,
    ISecurityEvents events) : IGroupDirectory
    where TUser : IdentityUser<TKey>
    where TRole : IdentityRole<TKey>
    where TKey : IEquatable<TKey>
{
    private const int MaxPageSize = 200;

    private readonly AuthWayDbContext<TKey>? _context = services.GetService<AuthWayDbContext<TKey>>();
    private readonly UserManager<TUser> _users = services.GetRequiredService<UserManager<TUser>>();
    private readonly RoleManager<TRole>? _roles = services.GetService<RoleManager<TRole>>();

    private AuthWayDbContext<TKey> Context => _context ?? throw DirectoryException.NoDatabase();

    public async Task<GroupSummary[]> GetAllAsync(CancellationToken cancellationToken)
    {
        var groups = await Context.Groups.AsNoTracking().ToListAsync(cancellationToken);
        var members = await Context.GroupMembers.GroupBy(m => m.GroupId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var groupRoles = await Context.GroupRoles.AsNoTracking().ToListAsync(cancellationToken);

        var names = new Dictionary<TKey, string?>();
        foreach (var roleId in groupRoles.Select(r => r.RoleId).Distinct())
            names[roleId] = _roles is null ? null : (await _roles.FindByIdAsync(Keys<TKey>.Format(roleId)))?.Name;
        var rolesOf = groupRoles.ToLookup(r => r.GroupId, r => names[r.RoleId]);

        return groups
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new GroupSummary(
                g.Id, g.ParentId, g.Name, g.Description, members.GetValueOrDefault(g.Id),
                [.. rolesOf[g.Id].OfType<string>().Order(StringComparer.OrdinalIgnoreCase)]))
            .ToArray();
    }

    public async Task<GroupMemberPage> GetMembersAsync(Guid id, int page, int pageSize, CancellationToken cancellationToken)
    {
        await FindAsync(id, cancellationToken);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var members = Context.GroupMembers.AsNoTracking().Where(m => m.GroupId == id);
        var total = await members.CountAsync(cancellationToken);
        // The users are in another context, so a page is a page of their keys, and only its users are loaded.
        var rows = await members.OrderBy(m => m.UserId)
            .Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = new List<GroupMember>(rows.Count);
        foreach (var row in rows)
        {
            var key = Keys<TKey>.Format(row.UserId);
            // A user the application deleted on its own is still listed, by id, so that it can be removed.
            var user = await _users.FindByIdAsync(key);
            items.Add(new GroupMember(key, user?.UserName, user?.Email, row.IsAdmin));
        }
        return new GroupMemberPage([.. items], total);
    }

    public async Task<Guid[]> GetGroupsOfUserAsync(string userId, CancellationToken cancellationToken)
    {
        var key = (await FindUserAsync(userId)).Id;
        return await Context.GroupMembers.Where(m => m.UserId.Equals(key)).Select(m => m.GroupId).ToArrayAsync(cancellationToken);
    }

    public async Task<Guid> CreateAsync(string name, string? description, Guid? parentId, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        await ChangeTreeAsync(async () =>
        {
            var parent = parentId is { } p ? await FindAsync(p, cancellationToken) : null;
            var group = new DbGroup { Id = id, ParentId = parentId, Description = Trim(description) };
            group.Name = await FreeNameAsync(name, parentId, group.Id, cancellationToken);
            group.Path = GroupPaths.Child(parent?.Path, group.Id);
            CheckDepth(GroupPaths.Depth(group.Path));
            Context.Groups.Add(group);
            await Context.SaveChangesAsync(cancellationToken);
            return Event(SecurityEventTypes.GroupCreated, group, ("parent", parent?.Name));
        }, cancellationToken);
        return id;
    }

    public Task UpdateAsync(Guid id, string name, string? description, CancellationToken cancellationToken) =>
        ChangeTreeAsync(async () =>
        {
            var group = await FindAsync(id, cancellationToken);
            var before = group.Name;
            group.Name = await FreeNameAsync(name, group.ParentId, id, cancellationToken);
            group.Description = Trim(description);
            await Context.SaveChangesAsync(cancellationToken);
            return Event(SecurityEventTypes.GroupUpdated, group, ("before", before == group.Name ? null : before));
        }, cancellationToken);

    public Task MoveAsync(Guid id, Guid? parentId, CancellationToken cancellationToken) =>
        ChangeTreeAsync(async () =>
        {
            var group = await FindAsync(id, cancellationToken);
            var parent = parentId is { } p ? await FindAsync(p, cancellationToken) : null;
            if (parent is not null && parent.Path.StartsWith(group.Path, StringComparison.Ordinal))
                throw new DirectoryException(DirectoryError.Conflict, "A group cannot be moved into itself or a group below it.");
            await FreeNameAsync(group.Name, parentId, id, cancellationToken);

            var subtree = await SubtreeAsync(group, cancellationToken);
            group.ParentId = parentId;
            Repath(subtree, group.Path, GroupPaths.Child(parent?.Path, id));
            CheckDepth(subtree.Max(g => GroupPaths.Depth(g.Path)));
            await Context.SaveChangesAsync(cancellationToken);
            return Event(SecurityEventTypes.GroupMoved, group, ("parent", parent?.Name ?? "(top)"));
        }, cancellationToken);

    public Task DeleteAsync(Guid id, bool deleteChildren, CancellationToken cancellationToken) =>
        ChangeTreeAsync(async () =>
        {
            var group = await FindAsync(id, cancellationToken);
            var subtree = await SubtreeAsync(group, cancellationToken);
            if (deleteChildren)
            {
                Context.Groups.RemoveRange(subtree);
            }
            else
            {
                var parentPath = group.Path[..^$"{id:N}/".Length];
                foreach (var child in subtree.Where(g => g.ParentId == id).ToList())
                {
                    await FreeNameAsync(child.Name, group.ParentId, child.Id, cancellationToken, leaving: id);
                    child.ParentId = group.ParentId;
                }
                Repath(subtree.Where(g => g.Id != id), group.Path, parentPath);
                // The children first: the database does not let a group with children go.
                await Context.SaveChangesAsync(cancellationToken);
                Context.Groups.Remove(group);
            }
            await Context.SaveChangesAsync(cancellationToken);
            return Event(SecurityEventTypes.GroupDeleted, group, ("subgroups", deleteChildren ? (subtree.Count - 1).ToString() : null));
        }, cancellationToken);

    public async Task SetMemberAsync(Guid id, string userId, bool member, CancellationToken cancellationToken)
    {
        var group = await FindAsync(id, cancellationToken);
        // Removing works also for a user the application deleted on its own.
        TKey key;
        if (member)
            key = (await FindUserAsync(userId)).Id;
        else if (!Keys<TKey>.TryParse(userId, out key))
            throw DirectoryException.NotFound($"The user {userId} does not exist.");

        var current = await Context.GroupMembers
            .FirstOrDefaultAsync(m => m.GroupId == id && m.UserId.Equals(key), cancellationToken);
        if (member && current is null)
            Context.GroupMembers.Add(new DbGroupMember<TKey> { GroupId = id, UserId = key });
        else if (!member && current is not null)
            Context.GroupMembers.Remove(current);
        var changed = await Context.SaveChangesAsync(cancellationToken) > 0;
        cache.Invalidate();
        if (changed)
            await events.RecordAsync(
                Event(member ? SecurityEventTypes.GroupMemberAdded : SecurityEventTypes.GroupMemberRemoved, group) with
                {
                    UserId = Keys<TKey>.Format(key),
                    UserName = (await _users.FindByIdAsync(Keys<TKey>.Format(key)))?.UserName,
                },
                CancellationToken.None);
    }

    public async Task SetAdminAsync(Guid id, string userId, bool admin, CancellationToken cancellationToken)
    {
        var group = await FindAsync(id, cancellationToken);
        if (!Keys<TKey>.TryParse(userId, out var key)
            || await Context.GroupMembers.FirstOrDefaultAsync(m => m.GroupId == id && m.UserId.Equals(key), cancellationToken) is not { } member)
            throw DirectoryException.NotFound($"The user {userId} is not a member of the group.");

        member.IsAdmin = admin;
        if (await Context.SaveChangesAsync(cancellationToken) > 0)
            await events.RecordAsync(
                Event(admin ? SecurityEventTypes.GroupAdminAdded : SecurityEventTypes.GroupAdminRemoved, group) with
                {
                    UserId = Keys<TKey>.Format(key),
                    UserName = (await _users.FindByIdAsync(Keys<TKey>.Format(key)))?.UserName,
                },
                CancellationToken.None);
    }

    public async Task SetRolesAsync(Guid id, string[] roles, CancellationToken cancellationToken)
    {
        if (_roles is null)
            throw new DirectoryException(
                DirectoryError.NotSupported,
                "The application has no roles: add them to Identity with AddRoles<TRole>().");
        var group = await FindAsync(id, cancellationToken);

        var wanted = new HashSet<TKey>();
        foreach (var name in roles)
        {
            var role = await _roles.FindByNameAsync(name)
                ?? throw DirectoryException.Invalid("roles", $"The role {name} does not exist.");
            wanted.Add(role.Id);
        }

        var current = await Context.GroupRoles.Where(r => r.GroupId == id).ToListAsync(cancellationToken);
        Context.GroupRoles.RemoveRange(current.Where(r => !wanted.Contains(r.RoleId)));
        Context.GroupRoles.AddRange(wanted.Except(current.Select(r => r.RoleId))
            .Select(roleId => new DbGroupRole<TKey> { GroupId = id, RoleId = roleId }));
        var changed = await Context.SaveChangesAsync(cancellationToken) > 0;
        cache.Invalidate();
        if (changed)
            await events.RecordAsync(
                Event(SecurityEventTypes.GroupRolesChanged, group, ("roles", roles.Length == 0 ? "(none)" : string.Join(", ", roles))),
                CancellationToken.None);
    }

    /// <summary>
    /// Changes the tree in a serializable transaction: two administrators moving groups at the same time could
    /// otherwise make a cycle. The one who loses gets a conflict.
    /// </summary>
    private async Task ChangeTreeAsync(Func<Task<SecurityEvent>> change, CancellationToken cancellationToken)
    {
        SecurityEvent done;
        try
        {
            await using var transaction = await Context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            done = await change();
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception e) when (LostToAnotherChange(e))
        {
            throw new DirectoryException(DirectoryError.Conflict, "The groups were changed at the same time. Try again.");
        }
        finally
        {
            cache.Invalidate();
        }
        await events.RecordAsync(done, CancellationToken.None);
    }

    private static SecurityEvent Event(string type, DbGroup group, params (string Name, string? Value)[] details) =>
        new(type, Details: details.Prepend(("group", group.Name)).Where(d => !string.IsNullOrEmpty(d.Item2))
            .ToDictionary(d => d.Item1, d => d.Item2));

    /// <summary>A row changed or removed meanwhile, a serialization failure (40001) or a deadlock (40P01, 1205).</summary>
    private static bool LostToAnotherChange(Exception? e) => e switch
    {
        null => false,
        DbUpdateConcurrencyException => true,
        DbException db when db.SqlState is "40001" or "40P01" || db.Message.Contains("deadlock", StringComparison.OrdinalIgnoreCase) => true,
        _ => LostToAnotherChange(e.InnerException),
    };

    private async Task<DbGroup> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await Context.Groups.FirstOrDefaultAsync(g => g.Id == id, cancellationToken)
            ?? throw DirectoryException.NotFound($"The group {id} does not exist.");

    private async Task<TUser> FindUserAsync(string id) =>
        (Keys<TKey>.TryParse(id, out _) ? await _users.FindByIdAsync(id) : null)
            ?? throw DirectoryException.NotFound($"The user {id} does not exist.");

    private Task<List<DbGroup>> SubtreeAsync(DbGroup group, CancellationToken cancellationToken)
    {
        var path = group.Path;
        return Context.Groups.Where(g => g.Path.StartsWith(path)).ToListAsync(cancellationToken);
    }

    private static void Repath(IEnumerable<DbGroup> groups, string from, string to)
    {
        foreach (var group in groups.ToList())
            group.Path = to + group.Path[from.Length..];
    }

    /// <summary>The trimmed name, when no other group with the same parent has it.</summary>
    private async Task<string> FreeNameAsync(
        string name, Guid? parentId, Guid id, CancellationToken cancellationToken, Guid? leaving = null)
    {
        name = name.Trim();
        if (name.Length is 0 or > 256)
            throw DirectoryException.Invalid("name", "The name must have from 1 to 256 characters.");

        var siblings = await Context.Groups
            .Where(g => g.ParentId == parentId && g.Id != id && g.Id != leaving)
            .Select(g => g.Name)
            .ToListAsync(cancellationToken);
        if (siblings.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw DirectoryException.Invalid("name", $"There is already a group named {name} here.");
        return name;
    }

    private void CheckDepth(int depth)
    {
        if (depth > options.MaxGroupDepth)
            throw new DirectoryException(
                DirectoryError.Conflict, $"The group tree may have at most {options.MaxGroupDepth} levels.");
    }

    private static string? Trim(string? text)
    {
        text = text?.Trim();
        if (text?.Length > 1000)
            throw DirectoryException.Invalid("description", "The description may have at most 1000 characters.");
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
