using System.Text;
using System.Text.Encodings.Web;

namespace Kododo.AuthWay.Account;

/// <summary>An email of the account pages, in the look of the pages.</summary>
/// <param name="Text">What happened, in a sentence or two.</param>
/// <param name="Fact">Shown in a frame, e.g. the device.</param>
/// <param name="FactText">More about the fact.</param>
/// <param name="Button">What the link does.</param>
/// <param name="Link">Where the button goes.</param>
/// <param name="Note">Smaller, under the button.</param>
internal sealed record AccountMail(
    string Subject, string Text, string? Fact = null, string? FactText = null, string? Button = null, string? Link = null,
    string? Note = null)
{
    // Tables and inline styles: many mail programs know nothing else.
    public string Html(string title, string footer, string accent, string? logo, string language)
    {
        const string font = "font-family:Inter,'Segoe UI',system-ui,-apple-system,Roboto,sans-serif;";
        const string muted = "font-size:13px;line-height:1.5;color:#565d68;";
        var color = Accent.For(accent, dark: false);
        var onColor = Accent.On(color);
        var html = new StringBuilder();
        html.Append($"""
            <!doctype html>
            <html lang="{E(language)}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{E(Subject)}</title></head>
            <body style="margin:0;padding:0;background:#f5f5f5">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f5f5f5"><tr><td align="center" style="padding:24px 16px">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:560px"><tr><td style="background:#ffffff;border:1px solid #e0e2e6;border-radius:10px;padding:28px;{font}color:#1c1f24">
            <table role="presentation" cellpadding="0" cellspacing="0"><tr>
            """);
        html.Append(logo is null
            ? $"""<td width="36" height="36" align="center" style="background:{color};border-radius:9px;{font}font-size:14px;font-weight:600;color:{onColor}">{E(Initials(title))}</td>"""
            : $"""<td><img src="{E(logo)}" alt="" height="36" style="display:block;height:36px;border:0"></td>""");
        html.Append($"""<td style="padding-left:12px;{font}font-size:16px;font-weight:600;color:#1c1f24">{E(title)}</td></tr></table>""");
        html.Append($"""<p style="margin:18px 0 0;{font}font-size:15px;line-height:1.5">{E(Text)}</p>""");
        if (Fact is not null)
        {
            html.Append($"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="margin-top:18px"><tr><td style="border:1px solid #e0e2e6;border-radius:10px;padding:12px 20px;{font}font-size:14px;font-weight:500;line-height:1.5">{E(Fact)}""");
            if (FactText is not null)
                html.Append($"""<br><span style="font-weight:400;{muted}">{E(FactText)}</span>""");
            html.Append("</td></tr></table>");
        }
        if (Button is not null && Link is not null)
            html.Append($"""<table role="presentation" cellpadding="0" cellspacing="0" style="margin-top:18px"><tr><td style="background:{color};border-radius:8px"><a href="{E(Link)}" style="display:inline-block;padding:12px 16px;{font}font-size:14px;font-weight:500;line-height:20px;color:{onColor};text-decoration:none">{E(Button)}</a></td></tr></table>""");
        if (Note is not null)
            html.Append($"""<p style="margin:18px 0 0;{font}{muted}">{E(Note)}</p>""");
        html.Append($"""</td></tr><tr><td align="center" style="padding-top:16px;{font}{muted}">{E(footer)}</td></tr></table></td></tr></table></body></html>""");
        return html.ToString();
    }

    private static string Initials(string title) =>
        string.Concat(title.Split([' ', '.', '-', '_'], StringSplitOptions.RemoveEmptyEntries).Take(2)
            .Select(w => char.ToUpperInvariant(w[0])));

    private static string E(string text) => HtmlEncoder.Default.Encode(text);
}
