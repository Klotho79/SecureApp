using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SecureApp.Relay;

/// <summary>
/// What an Admin/Modifier device read from Opicentrum: every staff name it could see (stored, so the pairing survives without a device
/// online) and, for the current month, what "Sály a ARIM 13-19 h" says per day ("yyyy-MM-dd" → the cell's text, empty = nobody).
/// Either part may be missing; a device sends the names only now and then.
/// </summary>
public sealed record DutyOpicentrumRequest(List<string>? Names, Dictionary<string, string>? Afternoon);

public sealed record DutyOpicentrumResult(int Renamed, int Added, int SlotsChanged, int StoredNames)
{
    public bool Changed => Renamed + Added + SlotsChanged > 0;
}

/// <summary>
/// Opicentrum as the source of names and of the afternoon roster (2026-12-16, user's own ask): the names it shows are stored, the surname-only
/// entries of the Robotická operativa list are completed to "Jméno Příjmení" through them, and the afternoon calendar is made to say exactly what
/// Opicentrum says. The relay never talks to Opicentrum itself — a device with the login reads it and posts here, so this is idempotent on purpose:
/// posting the same data twice changes nothing and bumps no revision (otherwise every device's "duty-changed" push would re-trigger the next post).
/// </summary>
public sealed partial class RelayDatabase
{
    private const int MinStoredOpicentrumNames = 5;

    /// <summary>A month page with fewer days than this was not read properly; it must never be allowed to empty the calendar.</summary>
    private const int MinOpicentrumAfternoonDays = 15;

    /// <summary>A day confirmed in the app a moment ago may not have reached Opicentrum yet (the device pushes it there first), so it is not cleared.</summary>
    private static readonly TimeSpan OpicentrumClearGrace = TimeSpan.FromMinutes(10);

    private static readonly HashSet<string> TitleWords = new(StringComparer.Ordinal)
    {
        "mudr", "mgr", "bc", "ing", "doc", "prof", "phd", "dis", "mba", "csc", "judr", "rndr", "dr", "pharmdr", "phdr",
    };

    private static string[] NameWords(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool IsTitleWord(string word) => word.EndsWith('.') || TitleWords.Contains(DutyWorkbook.Fold(word));

    /// <summary>"MUDr. Petr  Faltus" → "Petr Faltus"; null for anything that is not at least two words (a stray label, not a person).</summary>
    internal static string? CleanOpicentrumName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var words = NameWords(raw).Where(w => !IsTitleWord(w) && w.Any(char.IsLetter)).ToArray();
        return words.Length >= 2 ? string.Join(' ', words) : null;
    }

    /// <summary>
    /// A cell nobody is on: empty, or the page's own "VOLNÁ" (open) / "BLOKOVANÁ" (closed) — current clients send "" for those, older ones send the word.
    /// Exactly "volná", so a person called Volná/Volný is still a person.
    /// </summary>
    private static bool IsVacantAfternoonText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.Any(char.IsLetter)) return true;
        var folded = DutyWorkbook.Fold(text).Trim();
        return folded.Equals("volna", StringComparison.OrdinalIgnoreCase) || folded.StartsWith("blokovan", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Same words in any order, diacritics and case ignored — "Faltus Petr" and "Petr Faltus" share a key.</summary>
    private static string NameKey(string name)
        => string.Join(' ', NameWords(name).Select(DutyWorkbook.Fold).OrderBy(w => w, StringComparer.Ordinal));

    /// <summary>A list entry that is only a surname (as typed in the workbook), as opposed to a completed "Jméno Příjmení".</summary>
    private static bool IsSurnameOnly(string name) => !name.Trim().Contains(' ');

    private static string SurnameOf(string name)
    {
        var words = NameWords(name);
        return words.Length == 0 ? string.Empty : DutyWorkbook.Fold(words[^1]);
    }

    private void InitializeDutyOpicentrum(SqliteConnection connection)
        => Execute(connection, """
            CREATE TABLE IF NOT EXISTS opicentrum_people (
                name            TEXT PRIMARY KEY NOT NULL,
                updated_at_utc  TEXT NOT NULL
            )
            """);

    private static List<string> LoadOpicentrumNames(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var names = new List<string>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM opicentrum_people ORDER BY name COLLATE NOCASE";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            names.Add(reader.GetString(0));
        return names;
    }

    private sealed record DutyMemberInfo(string Key, string? LastFormal, string[] FormalWords, HashSet<string> DisplayTokens, HashSet<string> EmailTokens);

    private static List<DutyMemberInfo> ReadDutyMemberInfos(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var rows = new List<(Guid Id, string Display, string? Formal)>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT device_id, display_name, formal_name FROM directory_entries";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows.Add((Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        var result = new List<DutyMemberInfo>();
        foreach (var (id, display, formal) in rows)
        {
            var email = GetMemberEmailInTransaction(connection, transaction, id);
            var emailTokens = new HashSet<string>(StringComparer.Ordinal);
            if (email is not null)
            {
                var local = email.Split('@')[0];
                foreach (var token in local.Split(['.', '_', '-', '+'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var folded = new string(DutyWorkbook.Fold(token).Where(char.IsLetter).ToArray());
                    if (folded.Length >= 3) emailTokens.Add(folded);
                }
            }
            result.Add(new DutyMemberInfo(email ?? $"dev:{id}",
                formal is null ? null : DutyTokens(formal).LastOrDefault(),
                formal is null ? [] : NameWords(formal).Select(DutyWorkbook.Fold).ToArray(),
                DutyTokens(display).ToHashSet(), emailTokens));
        }
        return result;
    }

    /// <summary>
    /// Completes every surname-only list entry to "Jméno Příjmení" when exactly one stored Opicentrum person has that surname (two with the
    /// same surname are told apart by the paired member's own first name; otherwise the entry stays as it is). The surname from the workbook
    /// decides which word of the Opicentrum name is the surname, so the result is always first name first whatever order Opicentrum printed.
    /// Renames the list entry and every day assigned to it, in both calendars. Returns how many entries changed.
    /// </summary>
    private static int CompleteDutyNames(SqliteConnection connection, SqliteTransaction transaction, List<string> opicentrumNames, List<DutyMemberInfo> members)
    {
        var people = new List<(string Name, string? Key)>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT name, member_key FROM duty_people";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                people.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        var taken = people.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var renamed = 0;
        foreach (var (name, key) in people.Where(p => IsSurnameOnly(p.Name)))
        {
            var surname = DutyWorkbook.Fold(name.Trim());
            if (surname.Length == 0) continue;

            var candidates = opicentrumNames.Where(n => NameWords(n).Any(w => DutyWorkbook.Fold(w) == surname)).ToList();
            if (candidates.Count > 1 && key is not null && members.FirstOrDefault(m => m.Key == key) is { } member)
            {
                candidates = candidates.Where(c => NameWords(c).Where(w => DutyWorkbook.Fold(w) != surname)
                    .Select(DutyWorkbook.Fold).Any(w => member.FormalWords.Contains(w) || member.DisplayTokens.Contains(w))).ToList();
            }
            if (candidates.Count != 1) continue;

            var words = NameWords(candidates[0]);
            var at = Array.FindIndex(words, w => DutyWorkbook.Fold(w) == surname);
            var full = string.Join(' ', words.Where((_, i) => i != at).Append(words[at]));
            if (!taken.Add(full)) continue;

            NonQuery(connection, transaction, "UPDATE duty_people SET name = @n WHERE name = @o", ("@n", full), ("@o", name));
            NonQuery(connection, transaction, "UPDATE duty_slots SET person = @n WHERE person = @o", ("@n", full), ("@o", name));
            taken.Remove(name);
            renamed++;
        }
        return renamed;
    }

    /// <summary>
    /// Stores what a device read from Opicentrum and applies it: surname-only list entries become full names, and the afternoon calendar is
    /// made to match Opicentrum's "Sály a ARIM" column for every day it reported (a day it shows as empty is freed, a day with a person is
    /// confirmed for them — a person missing from the list is added to it and paired to a member by surname or e-mail).
    /// </summary>
    public DutyOpicentrumResult ApplyDutyOpicentrum(Guid deviceId, IReadOnlyList<string>? names, IReadOnlyDictionary<string, string>? afternoon)
    {
        var actor = "Opicentrum";
        _ = deviceId;
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var now = Format(DateTimeOffset.UtcNow);

        if (names is not null)
        {
            var cleaned = names.Select(CleanOpicentrumName).OfType<string>()
                .GroupBy(NameKey, StringComparer.Ordinal).Select(g => g.First()).ToList();
            if (cleaned.Count >= MinStoredOpicentrumNames)
            {
                NonQuery(connection, transaction, "DELETE FROM opicentrum_people");
                foreach (var name in cleaned)
                    NonQuery(connection, transaction, "INSERT INTO opicentrum_people (name, updated_at_utc) VALUES (@n, @now)", ("@n", name), ("@now", now));
            }
        }

        // The afternoon column itself shows full names of real Opicentrum people, so they are remembered even when the staff-name read gave
        // nothing (that read is a separate, heavier crawl) — otherwise a failed names read would leave the whole afternoon pass idle.
        if (afternoon is not null && afternoon.Count >= MinOpicentrumAfternoonDays)
        {
            var known = LoadOpicentrumNames(connection, transaction).Select(NameKey).ToHashSet(StringComparer.Ordinal);
            foreach (var text in afternoon.Values)
            {
                if (IsVacantAfternoonText(text)) continue;
                var person = CleanOpicentrumName(text);
                if (person is null || !known.Add(NameKey(person))) continue;
                NonQuery(connection, transaction, "INSERT OR IGNORE INTO opicentrum_people (name, updated_at_utc) VALUES (@n, @now)", ("@n", person), ("@now", now));
            }
        }

        EnsureAfternoonSynced(connection, transaction);
        var opicentrumNames = LoadOpicentrumNames(connection, transaction);

        AutoPairDuty(connection, transaction);
        var renamed = opicentrumNames.Count == 0 ? 0 : CompleteDutyNames(connection, transaction, opicentrumNames, ReadDutyMemberInfos(connection, transaction));

        var added = 0;
        var slotsChanged = 0;
        if (afternoon is not null && afternoon.Count >= MinOpicentrumAfternoonDays && opicentrumNames.Count > 0)
        {
            var byKey = opicentrumNames.ToDictionary(NameKey, n => n, StringComparer.Ordinal);
            var people = new Dictionary<string, string?>(StringComparer.Ordinal); // list name → member key
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT name, member_key FROM duty_people";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    people[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
            }

            foreach (var (dateText, text) in afternoon.OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;

                (string State, string? Person, string Kind, string UpdatedAt)? slot = null;
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = "SELECT state, person, kind, updated_at_utc FROM duty_slots WHERE calendar = 'afternoon' AND slot_date = @d";
                    command.Parameters.AddWithValue("@d", Iso(date));
                    using var reader = command.ExecuteReader();
                    if (reader.Read())
                        slot = (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2), reader.GetString(3));
                }
                if (slot is null) continue;
                var current = slot.Value;
                var before = current.State == "confirmed" ? current.Person ?? string.Empty : string.Empty;

                var hasText = !IsVacantAfternoonText(text);
                if (!hasText)
                {
                    // Nobody on Opicentrum. Only a confirmed open day is freed (never a request still awaiting approval, never a weekend someone set by hand),
                    // and not one confirmed seconds ago, which the device is still on its way to writing there.
                    if (current.State != "confirmed" || current.Kind != "open") continue;
                    if (DateTimeOffset.TryParse(current.UpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var changedAt)
                        && DateTimeOffset.UtcNow - changedAt < OpicentrumClearGrace)
                        continue;

                    NonQuery(connection, transaction,
                        "UPDATE duty_slots SET person = NULL, state = 'free', claimed_by_key = NULL, held = 0, ended_at = NULL, updated_at_utc = @now WHERE calendar = 'afternoon' AND slot_date = @d",
                        ("@now", now), ("@d", Iso(date)));
                    LogDuty(connection, transaction, DutyAfternoon, date, before, string.Empty, actor);
                    slotsChanged++;
                    continue;
                }

                // Text that is no known Opicentrum person (the page's own wording for a closed day, say) is left alone rather than guessed at.
                var cleaned = CleanOpicentrumName(text);
                if (cleaned is null || !byKey.TryGetValue(NameKey(cleaned), out var full)) continue;

                var listName = people.Keys.FirstOrDefault(p => !IsSurnameOnly(p) && NameKey(p) == NameKey(full));
                if (listName is null)
                {
                    listName = full;
                    NonQuery(connection, transaction, "INSERT OR IGNORE INTO duty_people (name, member_key, auto_paired) VALUES (@n, NULL, 0)", ("@n", listName));
                    people[listName] = null;
                    added++;
                }

                if (current.State == "confirmed" && current.Person == listName) continue;

                // Paired people carry their member key on the day; a person nobody is paired to yet gets it from the pairing run below.
                NonQuery(connection, transaction,
                    "UPDATE duty_slots SET person = @p, state = 'confirmed', claimed_by_key = (SELECT member_key FROM duty_people WHERE name = @p), ended_at = NULL, updated_at_utc = @now WHERE calendar = 'afternoon' AND slot_date = @d",
                    ("@p", listName), ("@now", now), ("@d", Iso(date)));
                LogDuty(connection, transaction, DutyAfternoon, date, before, listName, actor);
                slotsChanged++;
            }

            if (added > 0)
                AutoPairDuty(connection, transaction);
        }

        if (renamed > 0)
            BumpDutyRevision(connection, transaction, DutyRobot);
        if (renamed > 0 || added > 0 || slotsChanged > 0)
            BumpDutyRevision(connection, transaction, DutyAfternoon);

        transaction.Commit();
        return new DutyOpicentrumResult(renamed, added, slotsChanged, opicentrumNames.Count);
    }
}
