using System.Text;
using GLINT.Core.Settings;

namespace GLINT.Core.Agent;

/// <summary>
/// Links that open a message ready to send (nothing is sent): far more reliable than clicking through a compose UI.
/// </summary>
public static class MessageLinks
{
    /// <summary>Windows hands mailto: links to apps through a ~2k-character command line; Gmail URLs can be longer.</summary>
    internal const int MaxMailtoLength = 2_000, MaxGmailLength = 7_000;

    /// <summary>A draft email link, or null when the text is too long for a link (type it into the compose window instead).</summary>
    public static string? Email(MailApp app, string? to, string? subject, string? body)
    {
        var link = app == MailApp.Gmail
            ? $"https://mail.google.com/mail/?view=cm&fs=1&to={E(to)}&su={E(subject)}&body={E(body)}"
            : $"mailto:{E(to).Replace("%40", "@", StringComparison.Ordinal).Replace("%2C", ",", StringComparison.Ordinal)}?subject={E(subject)}&body={E(body)}";
        return link.Length <= (app == MailApp.Gmail ? MaxGmailLength : MaxMailtoLength) ? link : null;
    }

    /// <summary>Opens the WhatsApp chat with that number with the text typed in; null when it isn't a usable number.</summary>
    public static string? WhatsApp(string? phone, string? text)
    {
        var digits = new StringBuilder();
        foreach (var c in phone ?? "") if (char.IsAsciiDigit(c)) digits.Append(c);
        if (digits.Length is < 8 or > 15) return null;
        if (digits.Length == 10) digits.Insert(0, "91"); // a bare Indian mobile number; WhatsApp needs the country code
        return $"whatsapp://send?phone={digits}&text={E(text)}";
    }

    private static string E(string? s) => Uri.EscapeDataString(s?.Trim() ?? "");
}
