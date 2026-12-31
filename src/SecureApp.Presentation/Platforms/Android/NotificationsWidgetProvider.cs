using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Widget;
using Microsoft.Extensions.DependencyInjection;
using System.Linq;
using System.Text.Json;
using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Events;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.Contacts;
using SecureApp.Presentation.Duty;
using SecureApp.Presentation.Workplace;

namespace SecureApp.Presentation.Platforms.Android;

/// <summary>
/// Phase 7 home-screen widget (2026-09-22, NOTIFICATION_HUB_SPEC.md §9/§30). The reference image's own
/// three counter pills (design/notification-hub-reference/widget-reference.jpg) were removed
/// (2026-09-23, user's own explicit ask: "pilulky vyhoď a nech jen jeden řádek") in favor of a single
/// one-line "latest notification" ticker at the very top — the most recent non-System notification
/// (same exclusion <c>NotificationsViewModel</c>'s own Important/Unread counts already apply), tapping
/// it opens that notification's own detail exactly like a tapped OS notification already does (reuses
/// <see cref="Notifications.NativeNotificationRouter"/>'s existing "notificationId" extra).
///
/// Below it: a compact 5-day rozpis, today first (2026-09-22, user's own ask), reusing
/// <see cref="IWorkAssignmentRepository.GetByDateRangeAsync"/>/<c>AssignmentTypeCatalog</c>/
/// <c>AssignmentColorCatalog</c> — the exact same data/labels/per-device-customizable colors the
/// in-app Rozpis page itself uses, so the widget can never show a different schedule than the app. An
/// on-call/duty day (2026-09-23, user's own ask: "barevně zvýrazni služby") gets its text in
/// <c>widgetOnCallHighlight</c> instead of the plain muted color. Tapping the card pushes
/// <c>WorkplacePage</c> via a "widgetRoute" extra (<see cref="Notifications.PendingWidgetRouteRouter"/>).
///
/// Two update paths, both converging on <see cref="RefreshAsync"/>:
/// 1. <see cref="OnUpdate"/> — the normal Android widget lifecycle (added to home screen, or the
///    ~30-minute periodic floor Android enforces regardless of this provider's own
///    updatePeriodMillis — see notifications_widget_info.xml's own remarks).
/// 2. <see cref="WidgetRefreshSignal"/> — the real, fast-path trigger: subscribed once from
///    <see cref="MainApplication"/>'s OnCreate, fires immediately whenever a Notification OR a
///    WorkAssignment row changes (see that signal's own remarks for why it's a plain Domain-layer
///    event rather than a platform service), so the widget never visibly lags the in-app pages.
/// </summary>
[BroadcastReceiver(Label = "Oznámení – SecureApp", Exported = true)]
[IntentFilter(["android.appwidget.action.APPWIDGET_UPDATE"])]
[MetaData("android.appwidget.provider", Resource = "@xml/notifications_widget_info")]
public sealed partial class NotificationsWidgetProvider : AppWidgetProvider
{
    /// <summary>Subscribed once from MainApplication.OnCreate — see this class's own remarks.</summary>
    public static void SubscribeToChanges()
    {
        WidgetRefreshSignal.Changed += RequestUpdateAllWidgets;
    }

    /// <summary>Fire-and-forget, best-effort: a widget refresh failing must never affect the actual notification write that triggered it.</summary>
    internal static void RequestUpdateAllWidgets()
    {
        try
        {
            var context = global::Android.App.Application.Context;
            var manager = AppWidgetManager.GetInstance(context);
            var component = new ComponentName(context, Java.Lang.Class.FromType(typeof(NotificationsWidgetProvider)));
            var ids = manager?.GetAppWidgetIds(component);
            if (manager is null || ids is null || ids.Length == 0) return;
            _ = RefreshAsync(context, manager, ids);
        }
        catch
        {
            // Best-effort — see class remarks.
        }
    }

    private const string ActionToggleMode = "com.companyname.secureapp.presentation.WIDGET_TOGGLE_MODE";
    // The header's ‹ title › arrows: a month in the calendar view, a day in the Služby view (see StepOffset).
    private const string ActionNavPrev = "com.companyname.secureapp.presentation.WIDGET_CAL_PREV";
    private const string ActionNavNext = "com.companyname.secureapp.presentation.WIDGET_CAL_NEXT";
    private const string ActionNavToday = "com.companyname.secureapp.presentation.WIDGET_CAL_TODAY";
    private const string ShowDutyPreferenceKey = "widget_show_duty"; // legacy 2-state switch, still read once so an existing widget keeps its view
    private const string ModePreferenceKey = "widget_mode";
    private const string CalendarOffsetPreferenceKey = "widget_calendar_month_offset";
    private const string DutyDayOffsetPreferenceKey = "widget_duty_day_offset";

    // 2026-10-27, user's ask: "další v pořadí bude tedy kalendář, rozpis, služby, kalendář" — the one tap
    // target cycles Kalendář → Rozpis → Služby → Kalendář. Rozpis stays the default for a widget that never toggled.
    private const int ModeCalendar = 0;
    private const int ModeRozpis = 1;
    private const int ModeDuty = 2;
    private const int MaxCalendarMonthOffset = 12;
    // 2026-11-13, user's ask: "kdo sloužil včera a bude sloužit zítra a dál". DutyRosterStore keeps a week back,
    // and the sync reaches to the end of next month.
    private const int MinDutyDayOffset = -7;
    private const int MaxDutyDayOffset = 60;

    private static int GetMode()
    {
        var preferences = Microsoft.Maui.Storage.Preferences.Default;
        if (preferences.ContainsKey(ModePreferenceKey))
            return preferences.Get(ModePreferenceKey, ModeRozpis);
        return preferences.Get(ShowDutyPreferenceKey, false) ? ModeDuty : ModeRozpis;
    }

    private static int GetCalendarOffset() =>
        Math.Clamp(Microsoft.Maui.Storage.Preferences.Default.Get(CalendarOffsetPreferenceKey, 0), -MaxCalendarMonthOffset, MaxCalendarMonthOffset);

    private static int GetDutyDayOffset() =>
        Math.Clamp(Microsoft.Maui.Storage.Preferences.Default.Get(DutyDayOffsetPreferenceKey, 0), MinDutyDayOffset, MaxDutyDayOffset);

    /// <summary>True when <paramref name="action"/> was one of this widget's own in-place taps (state changed, redraw needed).</summary>
    private static bool HandleLocalAction(string? action)
    {
        var preferences = Microsoft.Maui.Storage.Preferences.Default;
        switch (action)
        {
            case ActionToggleMode:
                var next = (GetMode() + 1) % 3;
                preferences.Set(ModePreferenceKey, next);
                ResetOffsets();
                return true;
            case ActionNavPrev:
                StepOffset(-1);
                return true;
            case ActionNavNext:
                StepOffset(+1);
                return true;
            case ActionNavToday:
                ResetOffsets();
                return true;
            default:
                return false;
        }
    }

    /// <summary>The arrows page by month in the calendar view and by day in the Služby view.</summary>
    private static void StepOffset(int step)
    {
        var preferences = Microsoft.Maui.Storage.Preferences.Default;
        if (GetMode() == ModeDuty)
            preferences.Set(DutyDayOffsetPreferenceKey, Math.Clamp(GetDutyDayOffset() + step, MinDutyDayOffset, MaxDutyDayOffset));
        else
            preferences.Set(CalendarOffsetPreferenceKey, Math.Clamp(GetCalendarOffset() + step, -MaxCalendarMonthOffset, MaxCalendarMonthOffset));
    }

    private static void ResetOffsets()
    {
        var preferences = Microsoft.Maui.Storage.Preferences.Default;
        preferences.Set(CalendarOffsetPreferenceKey, 0);
        preferences.Set(DutyDayOffsetPreferenceKey, 0);
    }

    /// <summary>The Kalendář → Rozpis → Služby switch and the calendar's month arrows — flip the stored state and redraw in place, never opening the app.</summary>
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || !HandleLocalAction(intent?.Action))
        {
            base.OnReceive(context, intent);
            return;
        }

        var manager = AppWidgetManager.GetInstance(context);
        var ids = manager?.GetAppWidgetIds(new ComponentName(context, Java.Lang.Class.FromType(typeof(NotificationsWidgetProvider))));
        if (manager is null || ids is null || ids.Length == 0) return;
        _ = RefreshAsync(context, manager, ids, GoAsync());
    }

    public override void OnUpdate(Context? context, AppWidgetManager? appWidgetManager, int[]? appWidgetIds)
    {
        if (context is null || appWidgetManager is null || appWidgetIds is null || appWidgetIds.Length == 0) return;
        var pendingResult = GoAsync();
        _ = RefreshAsync(context, appWidgetManager, appWidgetIds, pendingResult);
    }

    // 2026-10-05, user's own ask: 7 days (a full week) instead of 5.
    private static readonly int[] DayRowIds =
    [
        Resource.Id.widget_day1, Resource.Id.widget_day2, Resource.Id.widget_day3, Resource.Id.widget_day4,
        Resource.Id.widget_day5, Resource.Id.widget_day6, Resource.Id.widget_day7,
    ];
    private static readonly int[] DayColorIds =
    [
        Resource.Id.widget_day1_color, Resource.Id.widget_day2_color, Resource.Id.widget_day3_color, Resource.Id.widget_day4_color,
        Resource.Id.widget_day5_color, Resource.Id.widget_day6_color, Resource.Id.widget_day7_color,
    ];
    private static readonly int[] DayLabelIds =
    [
        Resource.Id.widget_day1_label, Resource.Id.widget_day2_label, Resource.Id.widget_day3_label, Resource.Id.widget_day4_label,
        Resource.Id.widget_day5_label, Resource.Id.widget_day6_label, Resource.Id.widget_day7_label,
    ];
    private static readonly int[] DayTextIds =
    [
        Resource.Id.widget_day1_text, Resource.Id.widget_day2_text, Resource.Id.widget_day3_text, Resource.Id.widget_day4_text,
        Resource.Id.widget_day5_text, Resource.Id.widget_day6_text, Resource.Id.widget_day7_text,
    ];
    private const int DayCount = 7;

    private static async Task RefreshAsync(Context context, AppWidgetManager manager, int[] widgetIds, PendingResult? pendingResult = null)
    {
        try
        {
            // 2026-11-10, user's report "wiget je prázdný" after an update: Android fires the widget update as soon as
            // the new package is installed, before this app process has built its services — the old code simply
            // returned and the widget stayed blank until some data changed. Wait (bounded: a broadcast may only run
            // ~10 s) for the app to come up; MainActivity.OnResume redraws the widgets anyway when the app opens.
            INotificationRepository? notificationRepository = null;
            IWorkAssignmentRepository? workAssignmentRepository = null;
            for (var attempt = 0; attempt < 16; attempt++)
            {
                var services = IPlatformApplication.Current?.Services;
                notificationRepository = services?.GetService<INotificationRepository>();
                workAssignmentRepository = services?.GetService<IWorkAssignmentRepository>();
                if (notificationRepository is not null && workAssignmentRepository is not null) break;
                await Task.Delay(500);
            }

            if (notificationRepository is null || workAssignmentRepository is null) return;

            // System notifications (sync results, relay events, ...) excluded — same rule
            // NotificationsViewModel's own Important/Unread counts already apply (see
            // NotificationRepository.GetPagedAsync's own remarks) — informational noise, not the
            // "what's new" content this ticker line is for.
            var latest = (await notificationRepository.GetPagedAsync(NotificationFilter.Default, 20))
                .FirstOrDefault(n => n.Category != NotificationCategory.System);

            // 5 days starting from TODAY, not Monday (2026-09-22, user's own follow-up ask: "dej
            // widgetu tabulku 5 dní a aktuální den nahoru") — row 1 is always today, see ApplyDay's
            // own remarks for the matching highlight.
            var today = DateOnly.FromDateTime(DateTime.Today);
            var rangeAssignments = await workAssignmentRepository.GetByDateRangeAsync(today, today.AddDays(DayCount - 1));
            // A day can hold 2+ rows now (multiple concurrent workplaces) — see WorkplaceViewModel's own
            // remarks on the same ToDictionary crash this used to have.
            var byDate = rangeAssignments.GroupBy(a => a.Date).ToDictionary(g => g.Key, g => g.OrderBy(a => a.CreatedAtUtc).First());

            var views = new RemoteViews(context.PackageName, Resource.Layout.widget_notifications);

            if (latest is null)
            {
                views.SetTextViewText(Resource.Id.widget_latest_notification, "Žádná nová oznámení");
            }
            else
            {
                views.SetTextViewText(Resource.Id.widget_latest_notification, $"{latest.Title}: {latest.Body}");
                var openNotificationIntent = new Intent(context, typeof(MainActivity));
                openNotificationIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
                openNotificationIntent.PutExtra("notificationId", latest.Id.ToString());
                views.SetOnClickPendingIntent(Resource.Id.widget_latest_notification, PendingIntent.GetActivity(
                    context, latest.Id.GetHashCode(), openNotificationIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));
            }

            var openRozpisIntent = new Intent(context, typeof(MainActivity));
            openRozpisIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            openRozpisIntent.PutExtra("widgetRoute", nameof(Views.WorkplacePage));
            views.SetOnClickPendingIntent(Resource.Id.widget_card, PendingIntent.GetActivity(
                context, "widgetRozpis".GetHashCode(), openRozpisIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));

            // 2026-09-29, user's ask: "na widget dej i možnost otevřít kontakty" — ContactsPage IS a
            // real tab (unlike WorkplacePage), so a plain absolute route already lands correctly
            // highlighted; no WorkplaceRoute-style tab-fixup needed on the App.xaml.cs side.
            var openContactsIntent = new Intent(context, typeof(MainActivity));
            openContactsIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            openContactsIntent.PutExtra("widgetRoute", "//ContactsTab");
            views.SetOnClickPendingIntent(Resource.Id.widget_open_contacts, PendingIntent.GetActivity(
                context, "widgetContacts".GetHashCode(), openContactsIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));

            var myDuty = LoadMyDutyMarks();

            ApplyMode(context, views, today);
            if (GetMode() == ModeCalendar)
                await ApplyCalendarAsync(context, views, workAssignmentRepository, today, myDuty);

            for (var i = 0; i < DayCount; i++)
                ApplyDay(context, views, DayRowIds[i], DayColorIds[i], DayLabelIds[i], DayTextIds[i], today.AddDays(i), byDate.GetValueOrDefault(today.AddDays(i)), isToday: i == 0, myDuty);

            foreach (var id in widgetIds)
                manager.UpdateAppWidget(id, views);
        }
        catch (Exception ex)
        {
            // Best-effort — see class remarks; a stale/blank widget is far better than crashing the
            // whole app process the widget shares with. Logged (2026-11-10) so a blank widget can be diagnosed from the relay log.
            try { SecureApp.Presentation.Infrastructure.AppLog.Warning("Widget", "Aktualizace widgetu selhala.", ex); } catch { }
        }
        finally
        {
            pendingResult?.Finish();
        }
    }

    /// <summary>Which of the two self-signup duty calendars (Robotická operativa / Odpolední směny) a date is MY confirmed day on, if either.</summary>
    private readonly record struct MyDutyMark(bool Robot, bool Afternoon);

    /// <summary>
    /// My own confirmed days on Robotická operativa / Odpolední směny, straight from each calendar's
    /// on-disk cache (2026-12-16, user's ask: "přidej značení na widget ... v týdenním rozpisu i
    /// měsíčním") — these are a SecureApp-only self-signup feature (<see cref="DutyCalendarService"/>,
    /// calendar ids "robot"/"afternoon"), entirely separate from the <see cref="WorkAssignment"/> rows
    /// the rest of this widget shows, so without this a day confirmed there never appeared on the
    /// widget at all. Reads the same cache file <see cref="DutyCalendarService.LoadCachedCalendar"/>
    /// writes, directly (no DI/service instance needed, same "static store" pattern as
    /// <see cref="DutyRosterStore"/>/<see cref="PiccRosterStore"/>) — best-effort, empty on any failure
    /// or first-ever open (nothing cached yet).
    /// </summary>
    private static Dictionary<DateOnly, MyDutyMark> LoadMyDutyMarks()
    {
        var marks = new Dictionary<DateOnly, MyDutyMark>();

        static DutyCalendar? Load(string calendarId)
        {
            try
            {
                var path = Path.Combine(FileSystem.AppDataDirectory, "duty", $"calendar-{calendarId}.json");
                return File.Exists(path) ? JsonSerializer.Deserialize<DutyCalendar>(File.ReadAllText(path)) : null;
            }
            catch { return null; }
        }

        void Mark(string calendarId, bool isRobot)
        {
            if (Load(calendarId) is not { MyName: { } mine } calendar) return;
            foreach (var slot in calendar.Slots)
            {
                if (slot.State != "confirmed" || slot.Person != mine) continue;
                var date = slot.DateValue;
                marks[date] = isRobot
                    ? marks.GetValueOrDefault(date) with { Robot = true }
                    : marks.GetValueOrDefault(date) with { Afternoon = true };
            }
        }

        Mark(DutyCalendarService.Robot, isRobot: true);
        Mark(DutyCalendarService.Afternoon, isRobot: false);
        return marks;
    }

}
