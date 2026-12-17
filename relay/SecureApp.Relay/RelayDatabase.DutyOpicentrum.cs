using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SecureApp.Relay;

/// <summary>
/// What an Admin/Modifier device read from Opicentrum: every staff name it could see (stored, so the pairing survives without a device
/// online) and, for the current month, what "Sály a ARIM 13-19 h" says per day ("yyyy-MM-dd" → the cell's text, empty = nobody).
/// Either part may be missing; a device sends the names only now and then. Robot is the "Roboti bonus" column, same shape as Afternoon.
/// </summary>
public sealed record DutyOpicentrumRequest(List<string>? Names, Dictionary<string, string>? Afternoon, Dictionary<string, string>? Robot = null);

/// <summary>A day changed in the app that Opicentrum does not show yet — the posting device writes it there. Calendar is "robot" or "afternoon".</summary>
public sealed record DutyOpicentrumPush(string Calendar, string Date, string Person);

public sealed record DutyOpicentrumResult(int Renamed, int Added, int SlotsChanged, int StoredNames)
{
    public bool Changed => Renamed + Added + SlotsChanged > 0;
    public List<DutyOpicentrumPush> Push { get; init; } = [];
}

/// <summary>
/// Opicentrum as the source of names and the base of both duty rosters (2026-12-16/17, user's own ask): the names it shows are stored, the
/// surname-only entries of the Robotická operativa list are completed to "Jméno Příjmení" through them, and both calendars are kept equal to
/// their Opicentrum columns in both directions. The relay never talks to Opicentrum itself — a device with the login reads it and posts here, so
/// this is idempotent on purpose: posting the same data twice changes nothing and bumps no revision (otherwise every device's "duty-changed" push
/// would re-trigger the next post).
/// </summary>
public sealed partial class RelayDatabase
{
    private const int MinStoredOpicentrumNames = 5;

    /// <summary>A month page with fewer days than this was not read properly; it must never be allowed to empty the calendar.</summary>
    private const int MinOpicentrumAfternoonDays = 15;

    /// <summary>A day signed up in the app a moment before the very first reconciliation has not reached Opicentrum yet, so it is sent there instead of cleared.</summary>
    private static readonly TimeSpan OpicentrumClearGrace = TimeSpan.FromMinutes(10);

    private static readonly HashSet<string> TitleWords = new(StringComparer.Ordinal)
    {
        "mudr", "mgr", "bc", "ing", "doc", "prof", "phd", "dis", "mba", "csc", "judr", "rndr", "dr", "pharmdr", "phdr",
    };

    private static string[] NameWords(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool IsTitleWord(string word) => word.EndsWith('.') || TitleWords.Contains(DutyWorkbook.Fold(word));

    /// <summary>"MUDr. Petr  Faltus O1" → "Petr Faltus"; null for anything that is not at least two words (a stray label, not a person).</summary>
    internal static string? CleanOpicentrumName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        // A word with a digit is the page's duty tag ("O1", "O2"), not part of the name — left in, one person looked like two.
        var words = NameWords(raw).Where(w => !IsTitleWord(w) && w.Any(char.IsLetter) && !w.Any(char.IsDigit)).ToArray();
        return words.Length is >= 2 and <= 4 ? string.Join(' ', words) : null; // longer is page wording or a list, not one person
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
    {
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS opicentrum_people (
                name            TEXT PRIMARY KEY NOT NULL,
                updated_at_utc  TEXT NOT NULL
            )
            """);
        // Per calendar day: what Opicentrum showed and what the app held when the two were last reconciled.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS opicentrum_seen (
                calendar     TEXT NOT NULL,
                slot_date    TEXT NOT NULL,
                opicentrum   TEXT NOT NULL,
                app_person   TEXT NOT NULL,
                left_in_app  TEXT NOT NULL DEFAULT '',
                PRIMARY KEY (calendar, slot_date)
            )
            """);
    }

    /// <summary>
    /// Opicentrum cannot sign anybody off, only swap one person for another. So a person taken off a day in the app stays there: remembered
    /// here, so the next reconcile does not put them back, and the day can be taken by somebody else (whose request then swaps the name).
    /// </summary>
    private static void MarkLeftInApp(SqliteConnection connection, SqliteTransaction transaction, string calendar, DateOnly date, string person)
        => NonQuery(connection, transaction,
            "INSERT INTO opicentrum_seen (calendar, slot_date, opicentrum, app_person, left_in_app) VALUES (@c, @d, '', '', @p) " +
            "ON CONFLICT(calendar, slot_date) DO UPDATE SET left_in_app = CASE WHEN left_in_app = '' THEN @p ELSE left_in_app || char(10) || @p END",
            ("@c", calendar), ("@d", Iso(date)), ("@p", person));

    /// <summary>Per free day, the name Opicentrum still shows for somebody who was taken off it in the app.</summary>
    private static Dictionary<string, string> LoadLeftInApp(SqliteConnection connection, string calendar)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT slot_date, opicentrum, left_in_app FROM opicentrum_seen WHERE calendar = @c AND left_in_app <> ''";
        command.Parameters.AddWithValue("@c", calendar);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var left = reader.GetString(2).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var shown = reader.GetString(1);
            result[reader.GetString(0)] = shown.Length > 0 && left.Any(n => NameKey(n) == NameKey(shown)) ? shown : left[^1];
        }
        return result;
    }

    /// <summary>
    /// Two-way sync of one duty calendar with its odpoledky.php column ("Roboti bonus" / "Sály a ARIM"). The very first reconciliation takes Opicentrum as the base, empty days included
    /// (user's own ask: "ber co je na opicentru jako základ"). From then on only what changed since the last look moves: a change on
    /// Opicentrum is applied to the app (and so to the workbook), a change made in the app is handed back to be written to Opicentrum —
    /// that includes days of a later month signed up before Opicentrum could be read for it. A day marked as held is never freed.
    /// </summary>
    private static (int Added, int Changed) ApplyOpicentrumColumn(SqliteConnection connection, SqliteTransaction transaction, string calendar, IReadOnlyDictionary<string, string> column,
        Dictionary<string, string> byKey, List<DutyOpicentrumPush> push, string now)
    {
        var added = 0;
        var changed = 0;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var people = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT name FROM duty_people";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                people.Add(reader.GetString(0));
        }

        // An entirely empty column says nothing about who serves, so it never counts as a base to clear against.
        bool initial;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT 1 FROM opicentrum_seen WHERE calendar = @c AND left_in_app = '' LIMIT 1";
            command.Parameters.AddWithValue("@c", calendar);
            initial = command.ExecuteScalar() is null && column.Values.Any(v => !IsVacantAfternoonText(v));
        }

        foreach (var (dateText, text) in column.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;

            var shown = string.Empty;
            if (!IsVacantAfternoonText(text))
            {
                var cleaned = CleanOpicentrumName(text);
                if (cleaned is null || !byKey.TryGetValue(NameKey(cleaned), out var known)) continue;
                shown = known;
            }

            string app;
            bool held, keptAtStart;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT state, person, held, kind, updated_at_utc FROM duty_slots WHERE calendar = @c AND slot_date = @d";
                command.Parameters.AddWithValue("@c", calendar);
                command.Parameters.AddWithValue("@d", Iso(date));
                using var reader = command.ExecuteReader();
                if (!reader.Read()) continue;
                app = reader.GetString(0) == "confirmed" && !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty;
                held = reader.GetInt32(2) != 0;
                // The first pass never clears a day somebody set by hand on a weekend/holiday, or one signed up a moment ago.
                keptAtStart = reader.GetString(3) != "open"
                    || (DateTimeOffset.TryParse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var changedAt)
                        && DateTimeOffset.UtcNow - changedAt < OpicentrumClearGrace);
            }

            (string Shown, string App)? seen = null;
            var left = Array.Empty<string>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT opicentrum, app_person, left_in_app FROM opicentrum_seen WHERE calendar = @c AND slot_date = @d";
                command.Parameters.AddWithValue("@c", calendar);
                command.Parameters.AddWithValue("@d", Iso(date));
                using var reader = command.ExecuteReader();
                if (reader.Read())
                {
                    seen = (reader.GetString(0), reader.GetString(1));
                    left = reader.GetString(2).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                }
            }
            // Opicentrum still showing somebody who left in the app is not a change over there.
            var stillLeft = shown.Length > 0 && left.Any(n => NameKey(n) == NameKey(shown));
            void Remember(string person) => NonQuery(connection, transaction,
                "INSERT INTO opicentrum_seen (calendar, slot_date, opicentrum, app_person) VALUES (@c, @d, @o, @a) ON CONFLICT(calendar, slot_date) DO UPDATE SET opicentrum = @o, app_person = @a, " +
                // Once the app's person shows over there, whoever left earlier is history.
                "left_in_app = CASE WHEN @a <> '' AND @a = @o THEN '' ELSE left_in_app END",
                ("@c", calendar), ("@d", Iso(date)), ("@o", shown), ("@a", person));

            var changedThere = !stillLeft && (seen is null ? shown.Length > 0 || (initial && app.Length > 0 && !keptAtStart) : NameKey(shown) != NameKey(seen.Value.Shown));
            if (!changedThere)
            {
                if (seen is null)
                {
                    if (app.Length > 0 && date >= today) push.Add(new DutyOpicentrumPush(calendar, Iso(date), app));
                    else Remember(app);
                }
                else if (app != seen.Value.App || stillLeft)
                {
                    if (app.Length > 0 && NameKey(app) == NameKey(shown)) Remember(app);
                    // Not remembered until Opicentrum shows it, so a failed write is offered again. Clearing has no way into Opicentrum.
                    else if (app.Length > 0 && date >= today) push.Add(new DutyOpicentrumPush(calendar, Iso(date), app));
                }
                continue;
            }

            if (shown.Length == 0)
            {
                if (app.Length == 0 || held)
                {
                    Remember(app);
                    continue;
                }
                NonQuery(connection, transaction,
                    "UPDATE duty_slots SET person = NULL, state = 'free', claimed_by_key = NULL, ended_at = NULL, updated_at_utc = @now WHERE calendar = @c AND slot_date = @d",
                    ("@now", now), ("@c", calendar), ("@d", Iso(date)));
                LogDuty(connection, transaction, calendar, date, app, string.Empty, "Opicentrum");
                Remember(string.Empty);
                changed++;
                continue;
            }

            var listName = people.FirstOrDefault(p => !IsSurnameOnly(p) && NameKey(p) == NameKey(shown));
            if (listName is null)
            {
                listName = shown;
                NonQuery(connection, transaction, "INSERT OR IGNORE INTO duty_people (name, member_key, auto_paired) VALUES (@n, NULL, 0)", ("@n", listName));
                people.Add(listName);
                added++;
            }
            Remember(listName);
            if (app == listName) continue;

            NonQuery(connection, transaction,
                "UPDATE duty_slots SET ended_at = CASE WHEN person = @p THEN ended_at ELSE NULL END, person = @p, state = 'confirmed', claimed_by_key = (SELECT member_key FROM duty_people WHERE name = @p), updated_at_utc = @now WHERE calendar = @c AND slot_date = @d",
                ("@p", listName), ("@now", now), ("@c", calendar), ("@d", Iso(date)));
            LogDuty(connection, transaction, calendar, date, app, listName, "Opicentrum");
            changed++;
        }
        return (added, changed);
    }

    private static List<string> LoadOpicentrumNames(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var names = new List<string>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM opicentrum_people ORDER BY name COLLATE NOCASE";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            names.Add(reader.GetString(0));
        // Cleaned on the way out too: rows stored before a cleaning rule existed must not wait for the next staff-name post.
        return names.Select(CleanOpicentrumName).OfType<string>().GroupBy(NameKey, StringComparer.Ordinal).Select(g => g.First()).ToList();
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
    /// Renames the list entry and every day assigned to it, in both calendars; when the full name is already a list entry of its own, the
    /// surname-only one is merged into it. Returns how many entries changed.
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

        var completed = people.Where(p => !IsSurnameOnly(p.Name)).GroupBy(p => NameKey(p.Name), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var renamed = 0;
        foreach (var (name, key) in people.Where(p => IsSurnameOnly(p.Name)))
        {
            var surname = DutyWorkbook.Fold(name.Trim());
            if (surname.Length == 0) continue;

            var candidates = opicentrumNames.Where(n => NameWords(n).Any(w => DutyWorkbook.Fold(w) == surname)).ToList();
            if (candidates.Count == 0)
            {
                // The workbook drops a silent "h" the portal writes ("Erlichová" / "Ehrlichová").
                surname = surname.Replace("eh", "e");
                candidates = opicentrumNames.Where(n => NameWords(n).Any(w => DutyWorkbook.Fold(w).Replace("eh", "e") == surname)).ToList();
            }
            bool IsSurnameWord(string word) => DutyWorkbook.Fold(word) is var f && (f == surname || f.Replace("eh", "e") == surname);
            if (candidates.Count > 1 && key is not null && members.FirstOrDefault(m => m.Key == key) is { } member)
            {
                candidates = candidates.Where(c => NameWords(c).Where(w => !IsSurnameWord(w))
                    .Select(DutyWorkbook.Fold).Any(w => member.FormalWords.Contains(w) || member.DisplayTokens.Contains(w))).ToList();
            }
            if (candidates.Count != 1) continue;

            var words = NameWords(candidates[0]);
            var at = Array.FindIndex(words, IsSurnameWord);
            var full = string.Join(' ', words.Where((_, i) => i != at).Append(words[at]));

            if (completed.TryGetValue(NameKey(full), out var existing))
            {
                // Paired to two different members: not the same person, leave both.
                if (key is not null && existing.Key is not null && key != existing.Key) continue;
                full = existing.Name;
                NonQuery(connection, transaction, "UPDATE duty_people SET member_key = COALESCE(member_key, @k) WHERE name = @n",
                    ("@k", (object?)key ?? DBNull.Value), ("@n", full));
                NonQuery(connection, transaction, "DELETE FROM duty_people WHERE name = @o", ("@o", name));
                completed[NameKey(full)] = (full, existing.Key ?? key);
            }
            else
            {
                NonQuery(connection, transaction, "UPDATE duty_people SET name = @n WHERE name = @o", ("@n", full), ("@o", name));
                completed[NameKey(full)] = (full, key);
            }
            NonQuery(connection, transaction, "UPDATE duty_slots SET person = @n WHERE person = @o", ("@n", full), ("@o", name));
            NonQuery(connection, transaction,
                "UPDATE duty_slots SET claimed_by_key = (SELECT member_key FROM duty_people WHERE name = @n) WHERE person = @n AND claimed_by_key IS NULL", ("@n", full));
            renamed++;
        }
        return renamed;
    }

    /// <summary>
    /// Stores what a device read from Opicentrum and applies it: surname-only list entries become full names, and both calendars are reconciled
    /// with their columns (see <see cref="ApplyOpicentrumColumn"/>) — a person missing from the list is added to it and paired to a member by
    /// surname or e-mail.
    /// </summary>
    public DutyOpicentrumResult ApplyDutyOpicentrum(Guid deviceId, IReadOnlyList<string>? names, IReadOnlyDictionary<string, string>? afternoon, IReadOnlyDictionary<string, string>? robot = null)
    {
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
            foreach (var text in afternoon.Values.Concat(robot?.Values ?? []))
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

        var push = new List<DutyOpicentrumPush>();
        var byKey = opicentrumNames.ToDictionary(NameKey, n => n, StringComparer.Ordinal);
        (int Added, int Changed) Apply(string calendar, IReadOnlyDictionary<string, string>? column)
        {
            if (column is null || column.Count < MinOpicentrumAfternoonDays || opicentrumNames.Count == 0) return (0, 0);
            var applied = ApplyOpicentrumColumn(connection, transaction, calendar, column, byKey, push, now);
            if (applied.Added > 0)
                AutoPairDuty(connection, transaction);
            return applied;
        }

        var (added, slotsChanged) = Apply(DutyAfternoon, afternoon);
        var (robotAdded, robotChanged) = Apply(DutyRobot, robot);

        if (renamed > 0 || robotAdded > 0 || robotChanged > 0)
            BumpDutyRevision(connection, transaction, DutyRobot);
        if (renamed > 0 || added > 0 || slotsChanged > 0)
            BumpDutyRevision(connection, transaction, DutyAfternoon);
        transaction.Commit();
        return new DutyOpicentrumResult(renamed, added + robotAdded, slotsChanged + robotChanged, opicentrumNames.Count) { Push = push };
    }
}
