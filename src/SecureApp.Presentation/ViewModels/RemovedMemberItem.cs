using SecureApp.Domain.Enums;
using SecureApp.Domain.ValueObjects;

namespace SecureApp.Presentation.ViewModels;

/// <summary>One removed person in Admin → Nový člen (Verze B, 2026-11-23).</summary>
public sealed record RemovedMemberItem(RemovedMember Member)
{
    public string Title => string.IsNullOrEmpty(Member.Email) ? Member.DisplayName : $"{Member.DisplayName} — {Member.Email}";

    public string Detail
    {
        get
        {
            var role = Member.Role switch { Role.Admin => "Admin", Role.Modifier => "Modifier", Role.Viewer => "Viewer", Role.Redaktor => "Redaktor", _ => "role neurčena" };
            return $"{role}, odebrán {Member.RemovedAtUtc.ToLocalTime():d. M. yyyy}";
        }
    }
}
