using System.Reflection;

namespace Kododo.AuthWay.Authorization;

internal static class PermissionNames
{
    /// <summary>The policy of a permission is its name with this prefix.</summary>
    public const string PolicyPrefix = "perm:";

    public const int MaxLength = 128;

    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    public static bool IsValid(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= MaxLength
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':');

    public static void Validate(string? name)
    {
        if (!IsValid(name))
            throw new ArgumentException(
                $"'{name}' is not a permission name: use up to {MaxLength} letters, digits and the characters . - _ :");
    }

    public static string ToPolicy(string permission)
    {
        Validate(permission);
        return PolicyPrefix + permission;
    }

    /// <summary>The permission of a policy name, or <c>null</c> when the policy is not a permission.</summary>
    public static string? FromPolicy(string? policy) =>
        policy is not null && policy.StartsWith(PolicyPrefix, StringComparison.Ordinal) && IsValid(policy[PolicyPrefix.Length..])
            ? policy[PolicyPrefix.Length..]
            : null;
}

/// <summary>Permissions from the string constants of a class and of the classes nested in it.</summary>
internal static class PermissionConstants
{
    public static IEnumerable<PermissionDefinition> Read(Type type)
    {
        var group = type.GetCustomAttribute<PermissionGroupAttribute>()?.Title ?? type.Name;
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static).OrderBy(f => f.MetadataToken))
        {
            if (!field.IsLiteral || field.FieldType != typeof(string))
                continue;
            var described = field.GetCustomAttribute<PermissionAttribute>();
            yield return new PermissionDefinition(
                (string)field.GetRawConstantValue()!, group, described?.Title, described?.Description);
        }

        foreach (var nested in type.GetNestedTypes(BindingFlags.Public).OrderBy(t => t.MetadataToken))
            foreach (var permission in Read(nested))
                yield return permission;
    }
}
