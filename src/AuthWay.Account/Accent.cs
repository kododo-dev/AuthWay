using System.Globalization;

namespace Kododo.AuthWay.Account;

/// <summary>The application's color, made readable the way Way.Shell does it (accentFor in its theme.ts).</summary>
internal static class Accent
{
    public static string Css(string color) =>
        $":root {{ {Variables(color, dark: false)} }}\n@media (prefers-color-scheme: dark) {{ :root {{ {Variables(color, dark: true)} }} }}";

    /// <summary>Darker in light mode, lighter in dark mode, until text in it has a contrast of 4.5:1 on a selected row.</summary>
    public static string For(string color, bool dark)
    {
        var background = Parse(dark ? "#2b313b" : "#e6e6e6");
        var parts = Parse(color);
        for (var step = 0; step < 20; step++)
        {
            var amount = step / 20.0;
            var candidate = Array.ConvertAll(parts, c => Math.Round(dark ? c + (255 - c) * amount : c * (1 - amount)));
            if (Contrast(candidate, background) >= 4.5)
                return "#" + string.Concat(candidate.Select(c => ((int)c).ToString("x2", CultureInfo.InvariantCulture)));
        }
        return dark ? "#ffffff" : "#000000";
    }

    public static double Contrast(double[] a, double[] b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    public static double[] Parse(string color) =>
        [.. Enumerable.Range(0, 3).Select(i => (double)int.Parse(color.AsSpan(1 + i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture))];

    private static string Variables(string color, bool dark)
    {
        var accent = For(color, dark);
        return $"--accent: {accent}; --on-accent: {On(accent)};";
    }

    /// <summary>The text on the color.</summary>
    public static string On(string accent) => Contrast([255, 255, 255], Parse(accent)) >= 4.5 ? "#ffffff" : "#14161a";

    private static double Luminance(double[] color)
    {
        var c = Array.ConvertAll(color, v => v / 255 <= 0.03928 ? v / 255 / 12.92 : Math.Pow((v / 255 + 0.055) / 1.055, 2.4));
        return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
    }
}
