using Microsoft.Extensions.DependencyInjection;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Views;

namespace SecureApp.Presentation.Infrastructure;

/// <summary>
/// Shows admin announcements (2026-11-28, user's own ask: system messages that cannot be ignored like a chat message).
/// <see cref="CheckAsync"/> asks the relay what this device still has to acknowledge and, with the app in front, opens
/// each one in a full-screen window over the whole app and acknowledges it once the person closed it. In the
/// background it raises a normal OS notification instead (once per announcement); the window follows on return.
/// Called at connect, when the app comes back to the front, on the relay's "announcements-changed" nudge and from the
/// periodic background jobs — never reentrant, and never throws.
/// </summary>
internal static class AnnouncementPresenter
{
    private const string NotifiedPreferenceKey = "announcements_notified_ids";
    private const int NotifiedKeepCount = 60;
    private static int _busy;

    /// <summary>Set by the window's lifecycle events (App.CreateWindow). Starts true: a launch from the icon is in front.</summary>
    public static volatile bool IsForeground = true;

    public static async Task CheckAsync(IServiceProvider services)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        try
        {
            var service = services.GetRequiredService<IAnnouncementService>();
            var pending = await service.GetPendingAsync();
            if (pending.Count == 0) return;

            if (!IsForeground)
            {
                await NotifyOnceAsync(services, pending);
                return;
            }

            for (var i = 0; i < pending.Count; i++)
            {
                var navigation = await GetNavigationAsync();
                if (navigation is null) return; // login page, another modal open, or no window yet — a later check retries

                var announcement = pending[i];
                var page = new AnnouncementPage(announcement, pending.Count - i - 1);
                await MainThread.InvokeOnMainThreadAsync(() => navigation.PushModalAsync(page, true));
                await page.Completion;
                try { await MainThread.InvokeOnMainThreadAsync(() => navigation.PopModalAsync(true)); }
                catch (Exception ex) { AppLog.Warning(nameof(AnnouncementPresenter), "closing the announcement window failed", ex); }

                try { await service.AcknowledgeAsync(announcement.Id); }
                catch (Exception ex)
                {
                    // Offline right now: it is offered again on the next check — better twice than never.
                    AppLog.Warning(nameof(AnnouncementPresenter), "acknowledging an announcement failed", ex);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(AnnouncementPresenter), "checking announcements failed", ex);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    /// <summary>The navigation to push onto, or null when something else owns the screen (profile login, an open modal, no window).</summary>
    private static Task<INavigation?> GetNavigationAsync() =>
        MainThread.InvokeOnMainThreadAsync<INavigation?>(() =>
        {
            var page = Application.Current?.Windows.FirstOrDefault()?.Page;
            if (page is not Shell shell) return null;
            return shell.Navigation.ModalStack.Count > 0 ? null : shell.Navigation;
        });

    private static async Task NotifyOnceAsync(IServiceProvider services, IReadOnlyList<Announcement> pending)
    {
        var notified = ReadNotified();
        var fresh = pending.Where(a => !notified.Contains(a.Id.ToString())).ToList();
        if (fresh.Count == 0) return;

        using var scope = services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<INotificationRepository>();
        var native = scope.ServiceProvider.GetService<INativeNotificationService>();
        foreach (var announcement in fresh)
        {
            await Notifications.NotificationPublisher.PublishAnnouncementAsync(repository, announcement.Title, announcement.Body, announcement.Level, native);
            notified.Add(announcement.Id.ToString());
        }
        WriteNotified(notified);
    }

    private static List<string> ReadNotified()
    {
        try { return Preferences.Default.Get(NotifiedPreferenceKey, string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(); }
        catch { return []; }
    }

    private static void WriteNotified(List<string> ids)
    {
        try { Preferences.Default.Set(NotifiedPreferenceKey, string.Join(',', ids.TakeLast(NotifiedKeepCount))); }
        catch { /* the worst case is one repeated OS notification */ }
    }
}
