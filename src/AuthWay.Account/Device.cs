namespace Kododo.AuthWay.Account;

/// <summary>A short name of a browser and system, e.g. <c>Chrome, Windows</c>; mirrors device.ts of the panel.</summary>
internal static class Device
{
    // The first match wins: Edge and Opera also call themselves Chrome, and Chrome calls itself Safari.
    private static readonly (string Text, string Name)[] Browsers =
        [("Edg", "Edge"), ("OPR/", "Opera"), ("Firefox/", "Firefox"), ("Chrome/", "Chrome"), ("Safari/", "Safari")];

    private static readonly (string Text, string Name)[] Systems =
        [("iPhone", "iOS"), ("iPad", "iOS"), ("Android", "Android"), ("Windows", "Windows"), ("Mac OS X", "macOS"), ("Linux", "Linux")];

    public static string? Of(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return null;
        var names = new[] { Find(Browsers), Find(Systems) }.OfType<string>().ToArray();
        return names.Length > 0 ? string.Join(", ", names) : userAgent[..Math.Min(userAgent.Length, 60)];

        string? Find((string Text, string Name)[] list) =>
            list.FirstOrDefault(x => userAgent.Contains(x.Text, StringComparison.Ordinal)).Name;
    }
}
