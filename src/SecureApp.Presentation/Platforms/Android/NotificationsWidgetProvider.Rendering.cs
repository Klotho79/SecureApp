using Android.App;
using Android.Content;
using Android.Widget;
using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Presentation.Contacts;
using SecureApp.Presentation.Workplace;

namespace SecureApp.Presentation.Platforms.Android;

/// <summary>
/// Pure rendering/layout half of <see cref="NotificationsWidgetProvider"/> (2026-12-29 code-quality
/// split, Option A finding #7 — purely organizational, no behavior change): everything here turns
/// already-loaded state (today's assignments, duty entries, <see cref="MyDutyMark"/>) into
/// <see cref="RemoteViews"/> calls. The other file keeps the widget lifecycle, preferences-backed
/// mode/offset state, and <see cref="NotificationsWidgetProvider.RefreshAsync"/>'s own data loading.
/// </summary>
public sealed partial class NotificationsWidgetProvider
{
    private static readonly string[] CzechDayAbbreviations = ["Po", "Út", "St", "Čt", "Pá", "So", "Ne"];

    // Duty-roster rows (2026-09-29) — see widget_notifications.xml's own remarks on why this is a
    // fixed-row array (RemoteViews has no dynamic-length list without a RemoteViewsService adapter).
    private static readonly int[] DutyRowIds =
    [
        Resource.Id.widget_duty1, Resource.Id.widget_duty2, Resource.Id.widget_duty3, Resource.Id.widget_duty4,
        Resource.Id.widget_duty5, Resource.Id.widget_duty6, Resource.Id.widget_duty7, Resource.Id.widget_duty8,
        Resource.Id.widget_duty9, Resource.Id.widget_duty10,
    ];
    private static readonly int[] DutyTextIds =
    [
        Resource.Id.widget_duty1_text, Resource.Id.widget_duty2_text, Resource.Id.widget_duty3_text, Resource.Id.widget_duty4_text,
        Resource.Id.widget_duty5_text, Resource.Id.widget_duty6_text, Resource.Id.widget_duty7_text, Resource.Id.widget_duty8_text,
        Resource.Id.widget_duty9_text, Resource.Id.widget_duty10_text,
    ];
    // 2026-10-04, user's own ask: the bare 20dp icon was too small/imprecise to reliably tap — these
    // now point at the surrounding widget_duty{N}_phone_tap FrameLayout (widget_notifications.xml),
    // sized to match the row's own height (no visual change) with generous horizontal padding around
    // the same 20dp icon, so the real tap target is the whole cell, not just the icon's own pixels.
    private static readonly int[] DutyPhoneIds =
    [
        Resource.Id.widget_duty1_phone_tap, Resource.Id.widget_duty2_phone_tap, Resource.Id.widget_duty3_phone_tap, Resource.Id.widget_duty4_phone_tap,
        Resource.Id.widget_duty5_phone_tap, Resource.Id.widget_duty6_phone_tap, Resource.Id.widget_duty7_phone_tap, Resource.Id.widget_duty8_phone_tap,
        Resource.Id.widget_duty9_phone_tap, Resource.Id.widget_duty10_phone_tap,
    ];
    private const int MaxDutyRows = 10;

    /// <summary>Short suffix for <see cref="ApplyDay"/>'s own summary text / <see cref="ApplyCalendarAsync"/>'s cell ring — robot wins when (implausibly) both are confirmed on the same day, since it is the rarer/more specific commitment.</summary>
    private static string? DutyMarkLabel(Dictionary<DateOnly, MyDutyMark> myDuty, DateOnly date)
        => !myDuty.TryGetValue(date, out var mark) ? null
            : mark.Robot ? "Robotická operativa"
            : mark.Afternoon ? "Odpolední směna"
            : null;

    /// <summary>
    /// Rozpis ⇄ Služby (2026-09-26, user's ask): the card shows either the 5-day rozpis or one day's full
    /// duty list ("Pozice: Jméno", from the last Opicentrum sync — see DutyRosterStore), today unless the
    /// header arrows moved it. The toggle label names the other view and fires a broadcast back to this
    /// provider, not an app launch.
    /// </summary>
    private static void ApplyMode(Context context, RemoteViews views, DateOnly today)
    {
        var mode = GetMode();
        var showDuty = mode == ModeDuty;

        var toggleIntent = new Intent(context, typeof(NotificationsWidgetProvider));
        toggleIntent.SetAction(ActionToggleMode);
        views.SetOnClickPendingIntent(Resource.Id.widget_mode_toggle, PendingIntent.GetBroadcast(
            context, "widgetToggleMode".GetHashCode(), toggleIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));
        // The label names the view a tap leads to: Kalendář → Rozpis → Služby → Kalendář.
        views.SetTextViewText(Resource.Id.widget_mode_toggle, mode switch
        {
            ModeCalendar => "Rozpis ›",
            ModeRozpis => "Služby ›",
            _ => "Kalendář ›",
        });

        var rowsVisibility = mode == ModeRozpis ? global::Android.Views.ViewStates.Visible : global::Android.Views.ViewStates.Gone;
        foreach (var rowId in DayRowIds)
            views.SetViewVisibility(rowId, rowsVisibility);
        views.SetViewVisibility(Resource.Id.widget_calendar, mode == ModeCalendar ? global::Android.Views.ViewStates.Visible : global::Android.Views.ViewStates.Gone);
        // ‹ title › — the month in the calendar view, the day in the Služby view. INVISIBLE (not Gone) in the
        // Rozpis view so the header's spare width stays and Kontakty keeps its right edge.
        views.SetViewVisibility(Resource.Id.widget_cal_nav, mode != ModeRozpis ? global::Android.Views.ViewStates.Visible : global::Android.Views.ViewStates.Invisible);
        views.SetOnClickPendingIntent(Resource.Id.widget_cal_prev, NavBroadcast(context, ActionNavPrev));
        views.SetOnClickPendingIntent(Resource.Id.widget_cal_next, NavBroadcast(context, ActionNavNext));
        views.SetOnClickPendingIntent(Resource.Id.widget_cal_title, NavBroadcast(context, ActionNavToday));
        views.SetViewVisibility(Resource.Id.widget_duty_list, showDuty ? global::Android.Views.ViewStates.Visible : global::Android.Views.ViewStates.Gone);
        if (!showDuty) return;

        // Any day from a week back to the end of next month (2026-11-13, user's ask: "kdo sloužil včera a bude
        // sloužit zítra a dál") — the arrows step one day, tapping the date jumps back to today.
        var dayOffset = GetDutyDayOffset();
        var day = today.AddDays(dayOffset);
        views.SetTextViewText(Resource.Id.widget_cal_title, DutyDayTitle(day, dayOffset));

        // PICC doctor (2026-10-12, user's own ask: "aktualni lekar by byl videt ve wigetu jako
        // posledni jako PICC") — appended as one more duty-list row rather than a new always-visible
        // UI element, so "poslední" (last) is literal and no widget_notifications.xml layout change
        // was needed. Public to every device (PiccRosterStore caches only the doctor, never nurses —
        // see that store's own remarks), and only shown when it's actually for TODAY.
        var entries = DutyRosterStore.Get(day).ToList();
        if (dayOffset == 0 && PiccRosterStore.GetTodayDoctorName() is { } piccDoctor && entries.Count < MaxDutyRows)
            entries.Add(new DutyEntry("PICC", piccDoctor));

        if (entries.Count == 0)
        {
            views.SetViewVisibility(DutyRowIds[0], global::Android.Views.ViewStates.Visible);
            views.SetTextViewText(DutyTextIds[0], dayOffset == 0
                ? "Služby na dnešek zatím nejsou načtené — otevřete Rozpis v aplikaci."
                : "Služby na tento den nejsou načtené.");
            views.SetViewVisibility(DutyPhoneIds[0], global::Android.Views.ViewStates.Gone);
            for (var j = 1; j < MaxDutyRows; j++)
                views.SetViewVisibility(DutyRowIds[j], global::Android.Views.ViewStates.Gone);
            return;
        }

        // 2026-09-29, user's ask: "ke sloužícím přidej pictogram a na ktery když se klikne skopiruje
        // služební tel do tel k vytočení" — a phone icon next to whoever resolves to a dialable number
        // in ContactPhoneCache's offline snapshot of the shared contact directory (fuzzy name match,
        // same portal-name-mismatch handling OpicentrumParsing already solves). Intent.ActionDial always
        // just opens the dialer pre-filled — it can never place the call itself — same "never auto-dial"
        // rule ContactsViewModel.CallAsync already follows in-app.
        for (var i = 0; i < MaxDutyRows; i++)
        {
            if (i >= entries.Count)
            {
                views.SetViewVisibility(DutyRowIds[i], global::Android.Views.ViewStates.Gone);
                continue;
            }

            var entry = entries[i];
            views.SetViewVisibility(DutyRowIds[i], global::Android.Views.ViewStates.Visible);
            views.SetTextViewText(DutyTextIds[i], $"{entry.Position}: {entry.Name}");

            var dialNumber = ContactPhoneCache.TryFindPhone(entry.Name);
            if (dialNumber is null)
            {
                views.SetViewVisibility(DutyPhoneIds[i], global::Android.Views.ViewStates.Gone);
                continue;
            }

            views.SetViewVisibility(DutyPhoneIds[i], global::Android.Views.ViewStates.Visible);
            var dialIntent = new Intent(Intent.ActionDial, global::Android.Net.Uri.Parse("tel:" + dialNumber));
            views.SetOnClickPendingIntent(DutyPhoneIds[i], PendingIntent.GetActivity(
                context, ("widgetDial" + i).GetHashCode(), dialIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));
        }
    }

    // Month calendar (2026-10-27, user's ask: "měsíční kalendář, s čísly dnů a barevně odlišené služby,
    // dovolené, služební cesty, svátky"). A fixed Monday-first 6×7 grid for the same reason as the rows
    // above (no dynamic list in RemoteViews): each day is an inner TextView (number + fill colour) inside
    // an outer FrameLayout whose own background is the white "today" ring showing around the inner fill.
    private const int CalendarCells = 42;
    private static readonly int[] CalendarCellIds =
    [
        Resource.Id.widget_cal_c0, Resource.Id.widget_cal_c1, Resource.Id.widget_cal_c2, Resource.Id.widget_cal_c3, Resource.Id.widget_cal_c4, Resource.Id.widget_cal_c5, Resource.Id.widget_cal_c6,
        Resource.Id.widget_cal_c7, Resource.Id.widget_cal_c8, Resource.Id.widget_cal_c9, Resource.Id.widget_cal_c10, Resource.Id.widget_cal_c11, Resource.Id.widget_cal_c12, Resource.Id.widget_cal_c13,
        Resource.Id.widget_cal_c14, Resource.Id.widget_cal_c15, Resource.Id.widget_cal_c16, Resource.Id.widget_cal_c17, Resource.Id.widget_cal_c18, Resource.Id.widget_cal_c19, Resource.Id.widget_cal_c20,
        Resource.Id.widget_cal_c21, Resource.Id.widget_cal_c22, Resource.Id.widget_cal_c23, Resource.Id.widget_cal_c24, Resource.Id.widget_cal_c25, Resource.Id.widget_cal_c26, Resource.Id.widget_cal_c27,
        Resource.Id.widget_cal_c28, Resource.Id.widget_cal_c29, Resource.Id.widget_cal_c30, Resource.Id.widget_cal_c31, Resource.Id.widget_cal_c32, Resource.Id.widget_cal_c33, Resource.Id.widget_cal_c34,
        Resource.Id.widget_cal_c35, Resource.Id.widget_cal_c36, Resource.Id.widget_cal_c37, Resource.Id.widget_cal_c38, Resource.Id.widget_cal_c39, Resource.Id.widget_cal_c40, Resource.Id.widget_cal_c41,
    ];
    private static readonly int[] CalendarDayIds =
    [
        Resource.Id.widget_cal_d0, Resource.Id.widget_cal_d1, Resource.Id.widget_cal_d2, Resource.Id.widget_cal_d3, Resource.Id.widget_cal_d4, Resource.Id.widget_cal_d5, Resource.Id.widget_cal_d6,
        Resource.Id.widget_cal_d7, Resource.Id.widget_cal_d8, Resource.Id.widget_cal_d9, Resource.Id.widget_cal_d10, Resource.Id.widget_cal_d11, Resource.Id.widget_cal_d12, Resource.Id.widget_cal_d13,
        Resource.Id.widget_cal_d14, Resource.Id.widget_cal_d15, Resource.Id.widget_cal_d16, Resource.Id.widget_cal_d17, Resource.Id.widget_cal_d18, Resource.Id.widget_cal_d19, Resource.Id.widget_cal_d20,
        Resource.Id.widget_cal_d21, Resource.Id.widget_cal_d22, Resource.Id.widget_cal_d23, Resource.Id.widget_cal_d24, Resource.Id.widget_cal_d25, Resource.Id.widget_cal_d26, Resource.Id.widget_cal_d27,
        Resource.Id.widget_cal_d28, Resource.Id.widget_cal_d29, Resource.Id.widget_cal_d30, Resource.Id.widget_cal_d31, Resource.Id.widget_cal_d32, Resource.Id.widget_cal_d33, Resource.Id.widget_cal_d34,
        Resource.Id.widget_cal_d35, Resource.Id.widget_cal_d36, Resource.Id.widget_cal_d37, Resource.Id.widget_cal_d38, Resource.Id.widget_cal_d39, Resource.Id.widget_cal_d40, Resource.Id.widget_cal_d41,
    ];
    private static readonly int[] CalendarRowIds =
    [
        Resource.Id.widget_cal_row0, Resource.Id.widget_cal_row1, Resource.Id.widget_cal_row2,
        Resource.Id.widget_cal_row3, Resource.Id.widget_cal_row4, Resource.Id.widget_cal_row5,
    ];
    private static readonly string[] CzechMonthNames =
        ["Leden", "Únor", "Březen", "Duben", "Květen", "Červen", "Červenec", "Srpen", "Září", "Říjen", "Listopad", "Prosinec"];

    // Fixed calendar palette (2026-10-27, user's own pick: "služba červená, víkendy šedé, dovolená zelená,
    // SC žlutá") — deliberately NOT the per-device Nastavení colours, which are tuned for the app's own
    // light/dark surfaces and read poorly on the widget's dark translucent card.
    // Softened (2026-10-28, user's ask: "méně výrazné barvy nebo příjemnější pro oko") — same hues, muted.
    // Muted again (2026-10-29, user's ask: "ještě méně výrazné barvy") — darker, less saturated.
    private const int DutyFill = unchecked((int)0xFFA65F5F);
    private const int VacationFill = unchecked((int)0xFF4F8466);
    private const int TripFill = unchecked((int)0xFFB5A163);
    private const int WeekendFill = unchecked((int)0xFF484D52);
    private const int DayOffFill = unchecked((int)0xFF58798F);
    private const int SickFill = unchecked((int)0xFFA87A55);
    private const int HolidayFill = unchecked((int)0xFF7A6090);
    private const int WhiteText = unchecked((int)0xFFFFFFFF);
    private const int DarkText = unchecked((int)0xFF202020); // on the yellow trip fill
    private const int OtherMonthText = unchecked((int)0x66FFFFFF);
    private const int TodayRing = unchecked((int)0xFFD05A5A); // muted red frame for today
    private const int TodayText = unchecked((int)0xFFE87878);
    private const int AlertRing = unchecked((int)0xFFFF4081); // unstaffed position / afternoon shift
    // My own confirmed day on Robotická operativa / Odpolední směny (2026-12-16, user's ask) — distinct
    // from every fill/ring above, which all come from WorkAssignment and know nothing about either
    // self-signup duty calendar.
    private const int RobotMarkRing = unchecked((int)0xFF8B6AC8);
    private const int AfternoonMarkRing = unchecked((int)0xFF4DB4D3);

    private static async Task ApplyCalendarAsync(Context context, RemoteViews views, SecureApp.Domain.Interfaces.Repositories.IWorkAssignmentRepository repository, DateOnly today, Dictionary<DateOnly, MyDutyMark> myDuty)
    {
        var shown = today.AddMonths(GetCalendarOffset());
        var firstOfMonth = new DateOnly(shown.Year, shown.Month, 1);
        var lastOfMonth = firstOfMonth.AddMonths(1).AddDays(-1);
        var gridStart = firstOfMonth.AddDays(-(((int)firstOfMonth.DayOfWeek + 6) % 7));

        var assignments = await repository.GetByDateRangeAsync(gridStart, gridStart.AddDays(CalendarCells - 1));
        // Several rows can share a day — show the one that matters most (a duty beats a plain work row).
        var byDate = assignments.GroupBy(a => a.Date).ToDictionary(g => g.Key, g => g.OrderBy(CalendarRank).ThenBy(a => a.CreatedAtUtc).First());

        views.SetTextViewText(Resource.Id.widget_cal_title, $"{CzechMonthNames[shown.Month - 1]} {shown.Year}");

        views.SetInt(Resource.Id.widget_cal_legend_duty, "setTextColor", DutyFill);
        views.SetInt(Resource.Id.widget_cal_legend_vacation, "setTextColor", VacationFill);
        views.SetInt(Resource.Id.widget_cal_legend_trip, "setTextColor", TripFill);
        views.SetInt(Resource.Id.widget_cal_legend_off, "setTextColor", DayOffFill);
        views.SetInt(Resource.Id.widget_cal_legend_holiday, "setTextColor", HolidayFill);
        views.SetInt(Resource.Id.widget_cal_legend_gap, "setTextColor", AlertRing);
        var gapDates = StaffingGapStore.GapDates(today);

        // A month needs 4–6 rows; the unused trailing ones are hidden to give the widget its height back.
        var rowsNeeded = (lastOfMonth.DayNumber - gridStart.DayNumber) / 7 + 1;
        for (var row = 0; row < CalendarRowIds.Length; row++)
            views.SetViewVisibility(CalendarRowIds[row], row < rowsNeeded ? global::Android.Views.ViewStates.Visible : global::Android.Views.ViewStates.Gone);

        for (var i = 0; i < CalendarCells; i++)
        {
            var date = gridStart.AddDays(i);
            var inMonth = date.Month == shown.Month;
            var isToday = date == today;
            var fill = CalendarFill(byDate.GetValueOrDefault(date), date);
            // Adjacent-month days are dimmed; today only lightly, so it stays readable when it spills into the shown month's grid.
            if (fill is int solid && !inMonth)
                fill = (solid & 0x00FFFFFF) | (isToday ? unchecked((int)0x99000000) : 0x55000000);

            // Today: muted red number on an unfilled/dimmed cell (a filled cell keeps its white number — red on red would vanish).
            var textColor = isToday && (fill is null || !inMonth) ? TodayText
                : !inMonth ? OtherMonthText
                : fill == TripFill ? DarkText : WhiteText;

            views.SetTextViewText(CalendarDayIds[i], date.Day.ToString());
            views.SetInt(CalendarDayIds[i], "setTextColor", textColor);
            // Today is marked by the ring only — the cell keeps its own colour (user's ask: "aktuální den neměnit barvu jen orámování").
            views.SetInt(CalendarDayIds[i], "setBackgroundColor", fill ?? 0);
            // Ring priority: an unstaffed position / afternoon shift (StaffingGapChecker, a hospital-wide
            // alert) outranks everything; then MY OWN confirmed Robotická operativa / Odpolední směna day
            // (2026-12-16, user's ask); today's plain ring yields to either.
            var mark = DutyMarkLabel(myDuty, date);
            var ring = gapDates.Contains(date) ? AlertRing
                : mark == "Robotická operativa" ? RobotMarkRing
                : mark == "Odpolední směna" ? AfternoonMarkRing
                : isToday ? TodayRing : 0;
            views.SetInt(CalendarCellIds[i], "setBackgroundColor", ring);
        }
    }

    private static PendingIntent? NavBroadcast(Context context, string action)
    {
        var intent = new Intent(context, typeof(NotificationsWidgetProvider));
        intent.SetAction(action);
        return PendingIntent.GetBroadcast(context, action.GetHashCode(), intent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }

    /// <summary>"Včera 12.11." / "Dnes 13.11." / "Zítra 14.11.", any other day "Po 17.11.".</summary>
    private static string DutyDayTitle(DateOnly day, int offset)
    {
        var name = offset switch
        {
            -1 => "Včera",
            0 => "Dnes",
            1 => "Zítra",
            _ => CzechDayAbbreviations[((int)day.DayOfWeek + 6) % 7],
        };
        return $"{name} {day.Day}.{day.Month}.";
    }

    /// <summary>Ordinary work days stay unfilled so the special days stand out. Priority: the day's own entry (duty, leave, trip …), then a public holiday, then the weekend grey.</summary>
    private static int? CalendarFill(WorkAssignment? assignment, DateOnly date)
    {
        // A weekend/holiday is simply a day off: a leave entry (PS/VV/NV) there is dropped, so the cell keeps its
        // plain weekend/holiday colour — same rule as the in-app calendar.
        if (IsLeaveOnNonWorkingDay(assignment, date))
            assignment = null;

        if (assignment is not null)
        {
            var isDuty = assignment.Type == AssignmentType.OnCall || !string.IsNullOrEmpty(assignment.OnCallWorkplaceName);
            var type = isDuty ? AssignmentType.OnCall : assignment.Type;
            switch (type)
            {
                case AssignmentType.OnCall: return DutyFill;
                case AssignmentType.Vacation: return VacationFill;
                case AssignmentType.BusinessTrip:
                case AssignmentType.Training: return TripFill;
                case AssignmentType.SickLeave: return SickFill;
                case AssignmentType.DayOff:
                case AssignmentType.Other: return DayOffFill;
            }
        }

        if (CzechCalendar.HolidayName(date) is not null) return HolidayFill;
        return CzechCalendar.IsWeekend(date) ? WeekendFill : null;
    }

    /// <summary>True for a plain "Volno" entry (PS/VV/NV leave code) on a weekend or public holiday — meaningless there, so the widget treats the day as having no entry. A real duty on such a day is kept.</summary>
    private static bool IsLeaveOnNonWorkingDay(WorkAssignment? assignment, DateOnly date)
        => assignment is { Type: AssignmentType.DayOff }
           && string.IsNullOrEmpty(assignment.OnCallWorkplaceName)
           && CzechCalendar.DayKindLabel(date).Length > 0;

    private static int CalendarRank(WorkAssignment assignment)
    {
        if (assignment.Type == AssignmentType.OnCall || !string.IsNullOrEmpty(assignment.OnCallWorkplaceName))
            return 0;
        return assignment.Type switch
        {
            AssignmentType.BusinessTrip or AssignmentType.Training => 1,
            AssignmentType.Vacation => 2,
            AssignmentType.SickLeave => 3,
            AssignmentType.DayOff => 4,
            AssignmentType.Other => 5,
            _ => 6,
        };
    }

    private static void ApplyDay(Context context, RemoteViews views, int rowId, int colorId, int labelId, int textId, DateOnly date, WorkAssignment? assignment, bool isToday, Dictionary<DateOnly, MyDutyMark> myDuty)
    {
        var mark = DutyMarkLabel(myDuty, date);
        // Highlight (2026-09-22, user's own ask: "aktuální den nahoru a zvýraznit a taky nějaké
        // tmavší pozadí") — row 1 is always today (see RefreshAsync's own remarks), so this only ever
        // fires once; every other row keeps the layout XML's own plain/transparent background.
        if (isToday)
            views.SetInt(rowId, "setBackgroundResource", Resource.Drawable.widget_row_today_background);

        var dayAbbreviation = isToday ? "Dnes" : CzechDayAbbreviations[(int)date.DayOfWeek == 0 ? 6 : (int)date.DayOfWeek - 1];
        views.SetTextViewText(labelId, $"{dayAbbreviation} {date.Day}.{date.Month}.");

        // "Víkend" / a holiday's name (2026-09-26, same rule as the in-app Rozpis — see
        // AssignmentDayItem.DisplayTypeLabel): "Bez záznamu" only for an ordinary day with nothing yet.
        var dayKind = CzechCalendar.DayKindLabel(date);

        // Weekend/holiday with only a leave code (PS/VV/NV): shown as the plain "Víkend" / holiday name, no code.
        if (IsLeaveOnNonWorkingDay(assignment, date))
            assignment = null;

        if (assignment is null)
        {
            var noAssignmentText = dayKind.Length > 0 ? dayKind : "Bez záznamu";
            views.SetTextViewText(textId, mark is null ? noAssignmentText : $"{noAssignmentText} · {mark}");
            views.SetInt(colorId, "setBackgroundColor", ToAndroidColorInt(AssignmentColorCatalog.NoAssignmentSurfaceColor));
            return;
        }

        // WorkplaceName wins whenever it's set, regardless of type — same free-text-label convention
        // OpicentrumSyncService.MergeSpravavolnaAsync already relies on for AssignmentType.Other's own
        // descriptive text, now also used for the raw VV/NV/PS leave code on a DayOff day (2026-09-22,
        // user's own ask: "pokud je na webu PS dej PS ne volno" — the actual code, not the generic
        // "Volno" label every DayOff day would otherwise show identically).
        var text = !string.IsNullOrEmpty(assignment.WorkplaceName)
            ? assignment.WorkplaceName
            : AssignmentTypeCatalog.Label(assignment.Type);

        var isOnCallDuty = assignment.Type == AssignmentType.OnCall || !string.IsNullOrEmpty(assignment.OnCallWorkplaceName);
        if (dayKind.Length > 0 && assignment.Type == AssignmentType.OnCall && string.IsNullOrEmpty(assignment.OnCallWorkplaceName))
            text = $"{dayKind} + {AssignmentTypeCatalog.Label(AssignmentType.OnCall)}: {text}";
        else if (dayKind.Length > 0)
            text = $"{dayKind} · {text}";
        if (!string.IsNullOrEmpty(assignment.OnCallWorkplaceName))
            text += $" + {AssignmentTypeCatalog.Label(AssignmentType.OnCall)}: {assignment.OnCallWorkplaceName}";
        if (mark is not null)
            text += $" · {mark}";

        views.SetTextViewText(textId, text);
        // 2026-09-23, user's own ask: "barevně zvýrazni služby" — an on-call/duty day's own text (not
        // just its color square) gets a more vivid, distinct color instead of the plain muted one
        // every other day uses. Read from colors.xml via ContextCompat rather than duplicating the
        // hex values here, so there's exactly one place either ever needs updating.
        views.SetInt(textId, "setTextColor", AndroidX.Core.Content.ContextCompat.GetColor(context, isOnCallDuty
            ? Resource.Color.widgetOnCallHighlight
            : Resource.Color.widgetCardTextMuted));
        views.SetInt(colorId, "setBackgroundColor", ToAndroidColorInt(AssignmentColorCatalog.BaseColor(assignment.Type)));
    }

    /// <summary>Packs a MAUI <see cref="Microsoft.Maui.Graphics.Color"/> (0–1 float channels) into the plain ARGB int Android's own View.setBackgroundColor(int) expects — RemoteViews.SetInt only forwards a single int argument, so this can't go through MAUI's own Android color-conversion helpers (those work on real Views, not RemoteViews' reflection-based method calls).</summary>
    private static int ToAndroidColorInt(Microsoft.Maui.Graphics.Color color)
    {
        var a = (int)(color.Alpha * 255);
        var r = (int)(color.Red * 255);
        var g = (int)(color.Green * 255);
        var b = (int)(color.Blue * 255);
        return (a << 24) | (r << 16) | (g << 8) | b;
    }
}
