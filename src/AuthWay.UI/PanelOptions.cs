namespace Kododo.AuthWay.UI;

/// <summary>Settings of the admin panel, in <c>AddUiEditor</c>.</summary>
public sealed class PanelOptions
{
    /// <summary>
    /// The permission to change anything in the panel. Those let in without it only look. Default: none, so whoever
    /// opens the panel may change everything there.
    /// </summary>
    public string? EditPermission { get; set; }

    /// <summary>
    /// Shows the page with the settings of signing in, which the panel keeps in the database and which come before
    /// those in the code. Default: <c>true</c>; with <c>false</c> those saved before still apply.
    /// </summary>
    public bool LoginSettings { get; set; } = true;

    /// <summary>
    /// Shows the page with the applications, APIs and keys of the OpenID Connect server. Default: <c>true</c>; with
    /// <c>false</c> those added before still work.
    /// </summary>
    public bool Applications { get; set; } = true;
}
