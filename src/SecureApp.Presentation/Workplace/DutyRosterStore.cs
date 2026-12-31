using System.Globalization;
using System.Text.Json;

namespace SecureApp.Presentation.Workplace;

/// <summary>One person on duty: the sluzby7.php slot label (or "Odpolední 13-21 h" for the posunutá služba) and their name.</summary>
public sealed record DutyEntry(string Position, string Name);

/// <summary>
/// The whole team's duty roster per day (2026-09-26, user's ask: the widget can switch from the
/// rozpis to today's full duty list). The Opicentrum sync only writes the user's OWN assignments to
/// the database; this keeps the everyone-view it already downloads, in Preferences so the widget can
/// read it without the network.
/// </summary>
public static class DutyRosterStore
{
    // 2026-10-05 — Windows multi-profile login: prefixed per-profile, see ArchivedChatsStore's own remarks.
    private static string PreferenceKey => Profiles.ActiveProfile.PrefKey("opicentrum_duty_roster");
    private const int KeepPastDays = 7;

    public static IReadOnlyList<DutyEntry> Get(DateOnly date)
        => Load().TryGetValue(Key(date), out var day) ? day : [];

    /// <summary>Several days with one read of the stored roster (the per-day <see cref="Get"/> deserializes all of it each time).</summary>
    public static IReadOnlyDictionary<DateOnly, IReadOnlyList<DutyEntry>> GetMany(IEnumerable<DateOnly> dates)
    {
        var all = Load();
        return dates.Distinct().ToDictionary(d => d, d => all.TryGetValue(Key(d), out var day) ? (IReadOnlyList<DutyEntry>)day : []);
    }

    /// <summary>
    /// Replaces every day in [rangeStart, rangeEnd] whose month is in <paramref name="fetchedMonths"/> with the
    /// freshly synced data; days outside the range are kept, days older than a week dropped.
    /// <paramref name="fetchedMonths"/> (2026-12-31 bugfix, live report: the widget said "Služby nejsou
    /// načtené" for TODAY even though a sync had succeeded before) — a day in the requested range whose
    /// month's duty page simply failed to download THIS time (one bad request, no rows parsed) must never
    /// erase what an earlier, successful sync already cached here; only a month that genuinely came back
    /// with real day rows may overwrite/clear its own days. Same reasoning as
    /// <see cref="OpicentrumSyncService.RemoveStaleDutiesAsync"/>'s own <c>seenDutyMonths</c> guard on the
    /// Rozpis side — pass the same set through from <see cref="OpicentrumSyncService.SyncAsync"/>.
    /// </summary>
    public static void Save(DateOnly rangeStart, DateOnly rangeEnd, IReadOnlyDictionary<DateOnly, List<DutyEntry>> duty, IReadOnlySet<(int Year, int Month)> fetchedMonths)
    {
        var all = Load();
        var oldest = DateOnly.FromDateTime(DateTime.Today).AddDays(-KeepPastDays);
        foreach (var key in all.Keys.ToList())
        {
            var date = DateOnly.ParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (date < oldest)
            {
                all.Remove(key);
                continue;
            }
            if (date >= rangeStart && date <= rangeEnd && fetchedMonths.Contains((date.Year, date.Month)))
                all.Remove(key);
        }

        foreach (var (date, entries) in duty)
        {
            if (date >= rangeStart && date <= rangeEnd && entries.Count > 0)
                all[Key(date)] = entries;
        }

        Microsoft.Maui.Storage.Preferences.Default.Set(PreferenceKey, JsonSerializer.Serialize(all));
    }

    private static Dictionary<string, List<DutyEntry>> Load()
    {
        try
        {
            var json = Microsoft.Maui.Storage.Preferences.Default.Get(PreferenceKey, string.Empty);
            if (json.Length > 0 && JsonSerializer.Deserialize<Dictionary<string, List<DutyEntry>>>(json) is { } parsed)
                return parsed;
        }
        catch
        {
            // Corrupt/old format — start over; the next sync refills it.
        }
        return [];
    }

    private static string Key(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
