using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.ViewModels;

/// <summary>One waiting invitation in Admin → Nový člen (Verze B, 2026-11-23): who it is for and until when it works.</summary>
public sealed record OpenInviteItem(OpenPersonInvite Invite)
{
    public string Title => $"{Invite.DisplayName} — {Invite.Email}";

    public string Detail
    {
        get
        {
            var role = Invite.Role switch { Role.Viewer => "Viewer", Role.Redaktor => "Redaktor", _ => "Modifier" };
            return $"{role}, platí do {Invite.ExpiresAtUtc.ToLocalTime():d. M. HH:mm}";
        }
    }
}
