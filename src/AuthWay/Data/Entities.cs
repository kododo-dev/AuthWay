namespace Kododo.AuthWay.Data;

internal sealed class DbGroup
{
    public Guid Id { get; set; }

    public Guid? ParentId { get; set; }

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>The ids of the ancestors and of the group itself, e.g. <c>/a1b2.../c3d4.../</c>.</summary>
    public string Path { get; set; } = "";
}

/// <summary>A user's membership in a group; the user is referred to by the key of the application's user.</summary>
internal sealed class DbGroupMember<TKey>
{
    public Guid GroupId { get; set; }

    public TKey UserId { get; set; } = default!;

    /// <summary>The member manages the members of the group and of the groups below it.</summary>
    public bool IsAdmin { get; set; }
}

internal sealed class DbGroupRole<TKey>
{
    public Guid GroupId { get; set; }

    public TKey RoleId { get; set; } = default!;
}

/// <summary>A permission of a role; the role is referred to by the key of the application's role.</summary>
internal sealed class DbRolePermission<TKey>
{
    public TKey RoleId { get; set; } = default!;

    public string Permission { get; set; } = "";
}

internal sealed class DbSession<TKey>
{
    public Guid Id { get; set; }

    public TKey UserId { get; set; } = default!;

    /// <summary>SHA-256 of the key in the cookie.</summary>
    public byte[] KeyHash { get; set; } = [];

    /// <summary>The authentication ticket, protected with Data Protection.</summary>
    public byte[] Ticket { get; set; } = [];

    public DateTime CreatedAt { get; set; }

    public DateTime LastSeenAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    public string? IpAddress { get; set; }

    public string? UserAgent { get; set; }
}

/// <summary>
/// A security event. The users are kept by id as text and by name: the event stays when they are deleted.
/// </summary>
internal sealed class DbSecurityEvent
{
    public Guid Id { get; set; }

    public DateTime Time { get; set; }

    public string Type { get; set; } = "";

    public string? UserId { get; set; }

    public string? UserName { get; set; }

    public string? ActorId { get; set; }

    public string? ActorName { get; set; }

    public string? IpAddress { get; set; }

    public string? UserAgent { get; set; }

    /// <summary>A JSON object of texts.</summary>
    public string? Details { get; set; }
}

/// <summary>Settings changed in the panel, as JSON.</summary>
internal sealed class DbSetting
{
    public string Key { get; set; } = "";

    public string Value { get; set; } = "";
}
