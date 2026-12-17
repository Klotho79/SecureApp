using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Presentation.Workplace;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Gates the "Status" nav button on Nástěnka (2026-10-14, user's own ask). The full "Stav sálů"
/// board (every workplace, with notes) lives on its own page (<see cref="RoomStatusViewModel"/>/
/// <see cref="Views.RoomStatusPage"/> — opened by tapping the icon, "kompletní obsazení salů se
/// statusy a poznamkami"). Only staff actually tied to an operating-room-type workplace need the
/// button at all, so visibility is driven by today's own LOCAL rozpis entry — auto-synced from
/// Opicentrum (see <see cref="Domain.Interfaces.Services.IOpicentrumSyncService"/>'s own remarks),
/// never admin-assigned: if its <c>WorkplaceName</c> qualifies per <see cref="RoomWorkplaceKeywords"/>
/// (case-insensitive substring), the button shows. Admin always sees it regardless of their own
/// rozpis, so they can reach the full cross-workplace overview.
///
/// <see cref="MyRoomStatusRows"/> (2026-10-14, user's own correction of an earlier read-only-text
/// attempt: "chci aby na nastence byl status s rolovacim menu" — a status WITH a dropdown menu
/// right on the dashboard, not just text) — one row per qualifying sál, no need to open the full
/// board just to update their own status. Empty for Admin by default (no personal sál), who still
/// sees the button to reach the full board.
///
/// BUGFIX (same day, "chybi rolovaci menu"): this used to also require <c>a.WorkplaceId is not
/// null</c>, but Opicentrum-synced assignments NEVER have one (see
/// <see cref="RoomWorkplaceKeywords"/>'s own remarks) — the picker could never appear for anyone.
/// Now matches on <c>WorkplaceName</c> alone and derives the Guid deterministically from it.
///
/// 2026-10-15 design pass ("tohle je strasne osklive", then "zkus lepsi pouzitelnejsi navrh" — see
/// the Design-canvas mockups worked out with the user, matched against the app's own already-chosen
/// visual direction): the Picker dropdown is replaced by <see cref="RoomStatusOptionTile"/> —
/// a colour-coded grid of every option, tapping one saves immediately (no separate confirm step),
/// plus a small badge showing the current status at a glance. Colours come from
/// <see cref="RoomStatusPalette"/> (same Success/Info/Warn/Danger tokens as the rest of the app).
///
/// 2026-10-16 follow-up ("zmenil bych ten status vedle jen bud nazev salu a nastaveny status...
/// po kluknuti na status se otevre okno"): the inline tile grid is too much for the dashboard row
/// itself — the row now shows only the room name + current-status badge, and tapping it opens
/// <see cref="ActiveRoomStatusPicker"/> as a page-level overlay dialog containing the tile grid.
/// Only one dialog open at a time (tapping another row's badge, or the same one again, swaps/closes
/// it) — closed explicitly via its own "✕", same as any other modal in this app.
///
/// 2026-10-16 second follow-up ("tlacitko vse ma byt az v okne stav salu... status ma byt nezarazen
/// na sale pokud neni uzivatel na sale zarazen"): the card (and the "Vše ›" full-board button, now
/// living inside the dialog itself next to "✕" rather than on the dashboard card header) is always
/// shown — no longer hidden for staff with no qualifying sál today. When nobody has a qualifying
/// assignment, <see cref="MyRoomStatusRows"/> gets a single <see cref="MyRoomStatusItem.CreateUnassigned"/>
/// placeholder instead of being empty: its badge reads "Nezařazen na sále", and its tile grid is
/// still visible (so the user can see what the options would be) but disabled — see
/// <see cref="MyRoomStatusItem.HasAssignment"/> and the dialog's FlexLayout IsEnabled binding.
/// </summary>
public sealed partial class NotificationsViewModel
{
    [ObservableProperty]
    public partial bool CanSeeRoomStatus { get; set; }

    [ObservableProperty]
    public partial ObservableCollection<MyRoomStatusItem> MyRoomStatusRows { get; set; }

    [ObservableProperty]
    public partial MyRoomStatusItem? ActiveRoomStatusPicker { get; set; }

    public bool HasActiveRoomStatusPicker => ActiveRoomStatusPicker is not null;

    partial void OnActiveRoomStatusPickerChanged(MyRoomStatusItem? value) => OnPropertyChanged(nameof(HasActiveRoomStatusPicker));

    private void InitRoomStatusState()
    {
        CanSeeRoomStatus = false;
        MyRoomStatusRows = [];
        ActiveRoomStatusPicker = null;
    }

    /// <summary>Tapping a room's badge opens its picker dialog; tapping the same room again, or its dialog's "✕", closes it.</summary>
    [RelayCommand]
    private void ToggleRoomStatusPicker(MyRoomStatusItem? item)
    {
        if (item is null) return;
        ActiveRoomStatusPicker = ActiveRoomStatusPicker == item ? null : item;
    }

    [RelayCommand]
    private void CloseRoomStatusPicker() => ActiveRoomStatusPicker = null;

    private async Task LoadRoomStatusAsync()
    {
        try
        {
            CanSeeRoomStatus = true;

            var today = DateOnly.FromDateTime(DateTime.Today);
            var assignments = await _workAssignmentRepository.GetByDateRangeAsync(today, today);
            var todayNames = assignments
                .Select(a => !string.IsNullOrWhiteSpace(a.WorkplaceName) ? a.WorkplaceName! : a.Type.ToString())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            // 2026-10-14: a device's today's rozpis can carry more than one workplace (see
            // RoomStatusViewModel's own remarks) — every qualifying one counts, not just whichever
            // assignment happened to come back first. The same sál twice in a day is one row.
            var myQualifyingAssignments = assignments
                .Where(a => a.WorkplaceName is { } name && RoomWorkplaceKeywords.IsQualifying(name))
                .DistinctBy(a => a.WorkplaceName!, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // A sál is named once: under the card title when there is one, on the rows when there are more.
            var severalRooms = myQualifyingAssignments.Count > 1;
            TodaySummaryText = todayNames.Count == 0
                ? "Dnes bez přiřazení na rozpisu"
                : string.Join(" · ", todayNames
                    .Where(n => !severalRooms || !RoomWorkplaceKeywords.IsQualifying(n))
                    .Select(RoomLabel));

            // The two relay reads are independent — start the status list alongside the options
            // (only when there is a sál to show it for) instead of paying two round trips in a row.
            var statusOptionsTask = _roomStatusService.GetStatusOptionsAsync();
            var statusesTask = myQualifyingAssignments.Count > 0 ? _roomStatusService.ListAsync() : null;
            // WhenAll observes both faults; awaiting the options alone left a failed status list unobserved
            // (the "Nepozorovaná výjimka" logged when the relay was unreachable right after an update).
            await Task.WhenAll(statusOptionsTask, statusesTask ?? Task.CompletedTask);
            var statusOptions = statusOptionsTask.Result;

            if (statusesTask is null)
            {
                MyRoomStatusRows = [MyRoomStatusItem.CreateUnassigned(statusOptions)];
                return;
            }

            var statuses = statusesTask.Result;
            var statusByWorkplace = statuses.ToDictionary(s => s.WorkplaceId);
            MyRoomStatusRows = new ObservableCollection<MyRoomStatusItem>(myQualifyingAssignments
                .Select(a =>
                {
                    var id = RoomWorkplaceKeywords.DeterministicId(a.WorkplaceName!);
                    statusByWorkplace.TryGetValue(id, out var status);
                    return new MyRoomStatusItem(id, a.WorkplaceName!, statusOptions, status?.StatusText, status?.UpdatedByDisplayName, status?.UpdatedAtUtc, status?.NoteText, showName: severalRooms);
                }));
        }
        catch
        {
            // Best-effort, same tolerance as LoadChatQuickAccessAsync right above — a relay/local-DB
            // hiccup here shouldn't block the rest of Nástěnka from loading; just hide the button.
            CanSeeRoomStatus = false;
            MyRoomStatusRows = [];
        }
    }

    private static string RoomLabel(string name) =>
        RoomWorkplaceKeywords.IsQualifying(name)
        && !name.Contains("sál", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("ostatní", StringComparison.OrdinalIgnoreCase)
            ? $"Sál {name}"
            : name;

    /// <summary>Tapping a tile in the grid saves immediately — preserves whatever note is already set (NoteText omitted, relay-side COALESCE keeps it), only the status itself changes here.</summary>
    [RelayCommand]
    private async Task PickMyRoomStatusAsync(RoomStatusOptionTile? tile)
    {
        if (tile is null) return;
        var room = MyRoomStatusRows.FirstOrDefault(r => r.WorkplaceId == tile.WorkplaceId);
        // Defense in depth alongside the dialog's FlexLayout IsEnabled binding (see
        // MyRoomStatusItem.HasAssignment's own remarks) — the unassigned placeholder has nothing to save.
        if (room is null || !room.HasAssignment) return;
        var previousStatus = room.CurrentStatus;
        room.MarkSelected(tile.Text);
        // SetStatusAsync reports failure as false — roll the optimistic badge back so the dashboard
        // never shows a status that was not actually saved.
        if (!await _roomStatusService.SetStatusAsync(tile.WorkplaceId, tile.WorkplaceName, tile.Text))
            room.MarkSelected(previousStatus);
    }
}

/// <summary>One of the device's own qualifying sál(y), rendered on Nástěnka as a badge (current status) plus a grid of <see cref="RoomStatusOptionTile"/> — see this file's own remarks.</summary>
public sealed partial class MyRoomStatusItem : ObservableObject
{
    public Guid WorkplaceId { get; }
    public string WorkplaceName { get; }
    public bool HasAssignment { get; }
    public bool ShowName { get; }
    public string BadgeText => string.IsNullOrWhiteSpace(CurrentStatus) ? "Nezařazen" : CurrentStatus;
    public ObservableCollection<RoomStatusOptionTile> Options { get; }
    public string? UpdatedInfoText { get; }

    /// <summary>2026-10-22 ("na tlacitko stav meho salu dostat i tu poznamku kterou zadavaji modifier nebo admin") — the curated note from the full board, shown under the row and in the picker dialog.</summary>
    public string? NoteText { get; }
    public bool HasNote => !string.IsNullOrWhiteSpace(NoteText);

    [ObservableProperty]
    public partial string? CurrentStatus { get; set; }

    public RoomStatusCategory CurrentCategory => CurrentStatus is { Length: > 0 } s ? RoomStatusPalette.CategoryFor(s) : RoomStatusCategory.Neutral;
    public bool HasCurrentStatus => !string.IsNullOrWhiteSpace(CurrentStatus);

    partial void OnCurrentStatusChanged(string? value)
    {
        OnPropertyChanged(nameof(CurrentCategory));
        OnPropertyChanged(nameof(HasCurrentStatus));
        OnPropertyChanged(nameof(BadgeText));
    }

    public MyRoomStatusItem(Guid workplaceId, string workplaceName, IReadOnlyList<string> statusOptions, string? currentStatus, string? updatedByDisplayName, DateTimeOffset? updatedAtUtc, string? noteText = null, bool hasAssignment = true, bool showName = false)
    {
        ShowName = showName;
        NoteText = noteText;
        WorkplaceId = workplaceId;
        WorkplaceName = workplaceName;
        HasAssignment = hasAssignment;
        CurrentStatus = currentStatus;
        UpdatedInfoText = updatedAtUtc is { } utc ? $"{updatedByDisplayName} · {FormatRelative(utc)}" : null;
        Options = new ObservableCollection<RoomStatusOptionTile>(
            statusOptions.Select(text => new RoomStatusOptionTile(workplaceId, workplaceName, text, isSelected: text == currentStatus)));
    }

    /// <summary>2026-10-16 ("status ma byt nezarazen na sale pokud neni uzivatel na sale zarazen") —
    /// stands in for a real row when today's rozpis has no qualifying sál. Still opens the dialog
    /// (so "Vše ›" stays reachable even with nothing of your own to show), with the tile grid visible
    /// but disabled via <see cref="HasAssignment"/> rather than hidden outright.</summary>
    public static MyRoomStatusItem CreateUnassigned(IReadOnlyList<string> statusOptions) =>
        new(Guid.Empty, "Stav pracoviště", statusOptions, "Nezařazen na sále", null, null, hasAssignment: false);

    /// <summary>Called right after a tile is tapped, before the relay round-trip finishes — same optimistic-then-persist shape <see cref="NotificationsViewModel"/>'s other commands use.</summary>
    public void MarkSelected(string? status)
    {
        CurrentStatus = status;
        foreach (var option in Options) option.IsSelected = option.Text == status;
    }

    private static string FormatRelative(DateTimeOffset utc)
    {
        var delta = DateTimeOffset.UtcNow - utc;
        if (delta.TotalMinutes < 1) return "právě teď";
        if (delta.TotalMinutes < 60) return $"před {(int)delta.TotalMinutes} min";
        if (delta.TotalHours < 24) return $"před {(int)delta.TotalHours} h";
        return utc.ToLocalTime().ToString("d. M. HH:mm");
    }
}

/// <summary>One selectable status value in <see cref="MyRoomStatusItem.Options"/>'s grid. <see cref="DisplayCategory"/> is <see cref="RoomStatusCategory.Neutral"/> unless this tile is the selected one — so the color only shows up on whichever tile is active, not on every tile of that meaning.</summary>
public sealed partial class RoomStatusOptionTile : ObservableObject
{
    public Guid WorkplaceId { get; }
    public string WorkplaceName { get; }
    public string Text { get; }
    public RoomStatusCategory Category { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public RoomStatusCategory DisplayCategory => IsSelected ? Category : RoomStatusCategory.Neutral;

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(DisplayCategory));

    public RoomStatusOptionTile(Guid workplaceId, string workplaceName, string text, bool isSelected)
    {
        WorkplaceId = workplaceId;
        WorkplaceName = workplaceName;
        Text = text;
        Category = RoomStatusPalette.CategoryFor(text);
        IsSelected = isSelected;
    }
}
