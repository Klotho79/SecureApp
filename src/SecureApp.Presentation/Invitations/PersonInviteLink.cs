using System.Text.RegularExpressions;
using SecureApp.Presentation.Transport;

namespace SecureApp.Presentation.Invitations;

/// <summary>
/// The one place that knows what an invitation looks like on the wire (2026-11-21): the https link a person is sent
/// (<c>https://&lt;relay&gt;/join/&lt;token&gt;</c> — opens the relay's install page), the <c>secureapp://join/&lt;token&gt;</c> deep link
/// the page's "open in SecureApp" button fires, and a bare token. <see cref="TryParseToken"/> accepts all three, so a
/// pasted link, a tapped deep link and a hand-typed token end up in the same code path.
/// </summary>
public static partial class PersonInviteLink
{
    /// <summary>The link is for someone OUTSIDE the home network, so it always uses the relay's public address — never an admin's LAN/VPN address.</summary>
    public static string Build(string token)
    {
        var publicUri = RelayHttp.ToHttpUri(new Uri(RelayDefaults.PublicEndpoint));
        return new UriBuilder(publicUri) { Path = $"/join/{token}" }.Uri.GetLeftPart(UriPartial.Path);
    }

    public static string BuildDeepLink(string token) => $"secureapp://join/{token}";

    /// <summary>Pulls the token out of a pasted link, a deep link or a bare token; false for anything else (including a normal download link).</summary>
    public static bool TryParseToken(string? text, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var trimmed = text.Trim().Trim('"', '\'', '<', '>');
        var fromLink = LinkPattern().Match(trimmed);
        if (fromLink.Success)
        {
            token = fromLink.Groups[1].Value;
            return true;
        }

        if (BareTokenPattern().IsMatch(trimmed))
        {
            token = trimmed;
            return true;
        }

        return false;
    }

    // 24 random bytes as base64url = 32 characters; the bounds leave room for a future longer token without accepting prose.
    // Not anchored: the person often pastes the WHOLE shared message ("Pozvánka do SecureApp pro Jana: <link>\nOtevřete odkaz…"),
    // so the link is found anywhere in the text; the lookahead stops the token at the first character that cannot be in it.
    [GeneratedRegex(@"/join/([A-Za-z0-9_-]{16,128})(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant)]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{16,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex BareTokenPattern();
}
