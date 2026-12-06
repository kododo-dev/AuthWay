using Kododo.AuthWay.Settings;

namespace Kododo.AuthWay.Account;

/// <summary>An account of a public demo, shown on the sign-in page.</summary>
/// <param name="Name">User name or email to sign in with.</param>
/// <param name="Password">Its password.</param>
/// <param name="Description">A line about the account, e.g. what it may do.</param>
public sealed record DemoAccount(string Name, string Password, string? Description = null);

/// <summary>Settings of the account pages.</summary>
public sealed class AccountOptions : IAccountSettings
{
    /// <summary>Where the pages are. Default: <c>/account</c>.</summary>
    public string Path { get; set; } = "/account";

    /// <summary>
    /// The name of the application, in page titles and in authenticator apps. Default: the name of the application
    /// in the host environment.
    /// </summary>
    public string? Title { get; set; }

    /// <summary>The address of a logo shown before the title, e.g. <c>~/logo.svg</c>.</summary>
    public string? LogoUrl { get; set; }

    /// <summary>The color of buttons and links, as <c>#rrggbb</c>, made darker or lighter where text in it would be hard to
    /// read. Default: <c>#1d5fd1</c>.</summary>
    public string AccentColor { get; set; } = "#1d5fd1";

    /// <summary>Lets anyone create an account. Default: <c>false</c>. The panel can change it.</summary>
    public bool AllowRegistration { get; set; }

    /// <summary>Lets users delete their own account. Default: <c>false</c>. The panel can change it.</summary>
    public bool AllowDeletion { get; set; }

    /// <summary>
    /// Writes to users with a confirmed address about a sign-in from a new device and about changes of the password,
    /// email, passkeys, external logins and second factor, when the application registers the <c>IEmailSender</c> of
    /// Identity. With <see cref="PublicUrl"/> the emails have a button "This was not me". Default: <c>true</c>.
    /// </summary>
    public bool SecurityEmails { get; set; } = true;

    /// <summary>
    /// The address of the application in links sent by email, e.g. <c>https://app.example.com</c>. Without it the
    /// links use the host of the request, but only in Development or when <c>AllowedHosts</c> lists the hosts of the
    /// application; otherwise the pages send no emails with links, as whoever sends a request with another host would
    /// get a link to it into the email. Behind a proxy that sets the host from <c>X-Forwarded-Host</c>, set this.
    /// </summary>
    public string? PublicUrl { get; set; }

    /// <summary>
    /// Emails with links to one address within <see cref="LimitWindow"/>, from pages anybody may open and from a change
    /// of the email address. Over the limit nothing is sent. Default: 3.
    /// </summary>
    public int EmailsPerAddress { get; set; } = 3;

    /// <summary>
    /// Such emails asked for from one IP address, or by one signed-in user, within <see cref="LimitWindow"/>. IPv6
    /// addresses count by their /64 network. Behind a proxy the application needs <c>UseForwardedHeaders</c>, or every
    /// request comes from the proxy. Default: 10.
    /// </summary>
    public int RequestsPerClient { get; set; } = 10;

    /// <summary>The time in which <see cref="EmailsPerAddress"/> and <see cref="RequestsPerClient"/> count. Default: 15 minutes.</summary>
    public TimeSpan LimitWindow { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// A role that makes someone an administrator. While nobody has it, the application writes a link to its log when
    /// it starts; whoever opens it creates the first administrator. Default: none.
    /// </summary>
    public string? FirstAdminRole { get; set; }

    /// <summary>External providers turned off in the panel.</summary>
    internal IReadOnlySet<string> DisabledProviders { get; set; } = new HashSet<string>();

    IReadOnlySet<string> IAccountSettings.DisabledProviders
    {
        get => DisabledProviders;
        set => DisabledProviders = value;
    }

    /// <summary>
    /// An account shown on the sign-in page with its password and a button that fills them in. Only for a public
    /// demo: everyone who opens the page can sign in with it. Default: none.
    /// </summary>
    public DemoAccount? DemoAccount { get; set; }

    internal HashSet<string> TwoFactorRoles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Users with one of the roles, also from a group, must set up an authenticator app before these pages sign them
    /// in with a password or an external login, and cannot turn it off.
    /// </summary>
    public AccountOptions RequireTwoFactorFor(params string[] roles)
    {
        TwoFactorRoles.UnionWith(roles);
        return this;
    }
}
