using System.ComponentModel;

namespace Kododo.AuthWay.Data;

/// <summary>Keys of users and roles as strings, converted the way Identity's stores do.</summary>
internal static class Keys<TKey>
{
    private static readonly TypeConverter Converter = TypeDescriptor.GetConverter(typeof(TKey));

    public static string Format(TKey key) => Converter.ConvertToInvariantString(key) ?? "";

    public static bool TryParse(string text, out TKey key)
    {
        key = default!;
        try
        {
            if (Converter.ConvertFromInvariantString(text) is not TKey parsed)
                return false;
            key = parsed;
            return true;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or NotSupportedException or OverflowException)
        {
            return false;
        }
    }
}

/// <summary>The materialized paths of groups: <c>/id/id/</c>, from the top of the tree to the group itself.</summary>
internal static class GroupPaths
{
    public static string Child(string? parentPath, Guid id) => $"{parentPath ?? "/"}{id:N}/";

    public static Guid[] Ids(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(id => Guid.ParseExact(id, "N")).ToArray();

    public static int Depth(string path) => path.Count(c => c == '/') - 1;
}
