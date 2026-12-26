using System.Runtime.InteropServices;
using SecureApp.Presentation.Profiles;

namespace SecureApp.Presentation.Infrastructure;

/// <summary>
/// 2026-12-20, user's ask: "Na pc verzi udelej automaticke odhlaseni na 10 min". The Windows app is shared
/// through password-protected profiles (<see cref="ActiveProfile"/>); when nobody touches the PC for the
/// time chosen in Settings → Profil (<see cref="IdleLogoutSetting"/>, default 10 min, 0 = off) the session
/// logs out the same way Settings → Profil → "Odhlásit se" does
/// (<see cref="ActiveProfile.ClearAndRestart"/>: the process restarts on the profile login page).
///
/// Idle time is the SYSTEM-wide time since the last keyboard/mouse input (<c>GetLastInputInfo</c>), not
/// time since the last click inside this app: someone working in another window right next to the app
/// has not walked away and must not be thrown out, while a PC left alone is logged out no matter which
/// window was in front. Does nothing when no profile is active (single-user install, dev override) —
/// there is no login page to return to.
/// </summary>
public static class IdleLogout
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);

    private static IDispatcherTimer? _timer;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>Starts the watcher once for the process' window; later calls are ignored.</summary>
    public static void Start(IDispatcher dispatcher)
    {
        if (_timer is not null || ActiveProfile.Current is null) return;

        _timer = dispatcher.CreateTimer();
        _timer.Interval = CheckInterval;
        _timer.Tick += (_, _) => Check();
        _timer.Start();
    }

    private static void Check()
    {
        try
        {
            var limitMinutes = IdleLogoutSetting.Minutes; // read each tick: a change in Settings applies at once
            if (limitMinutes <= 0) return; // switched off

            var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info)) return;

            // Both values are 32-bit millisecond tick counts that wrap together, so the unsigned difference stays right.
            var idle = TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
            if (idle < TimeSpan.FromMinutes(limitMinutes)) return;

            AppLog.Event("windows.idle-logout", ("idleMinutes", Math.Round(idle.TotalMinutes)));
            ActiveProfile.ClearAndRestart();
        }
        catch (Exception ex)
        {
            AppLog.Error(nameof(IdleLogout), "idle check failed", ex);
        }
    }
}
