using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.Notifications;

namespace SecureApp.Presentation.Workplace;

/// <summary>
/// <see cref="OpicentrumSyncService.PushNoteAsync"/> half of <see cref="OpicentrumSyncService"/> (2026-12-31
/// code-quality split, Option A finding #5 — purely organizational, no behavior change): writing a note
/// to pozadavky.php and the regexes that read its form's true current values. Everything else (credentials,
/// the main Rozpis sync, roster/duty fetches, afternoon shifts) stays in the other files.
/// </summary>
public sealed partial class OpicentrumSyncService
{
    /// <summary>Nominative Czech month names, matching pozadavky.php's own month dropdown exactly (0-based, so index Month-1) — used to reproduce its submit button's own label text (<c>"Změnit požadavky na {měsíc}"</c>) in <see cref="PushNoteAsync"/>.</summary>
    private static readonly string[] PozadavkyMonthNames =
    [
        "Leden", "Únor", "Březen", "Duben", "Květen", "Červen",
        "Červenec", "Srpen", "Září", "Říjen", "Listopad", "Prosinec"
    ];

    /// <summary>
    /// Writes to pozadavky.php — the Opicentrum leave-REQUEST form (2026-09-22, user's own ask: "chci
    /// aby se poznamka propsala do webu"). A real WRITE to the user's actual hospital scheduling
    /// system, not local-only — handled with real care:
    ///
    /// The form covers the WHOLE month in one POST (one &lt;form&gt;, ~4 fields × every day), so
    /// pushing a note means re-submitting every other day's fields completely unchanged, not just the
    /// target day's own. A genuine trap found reading the real page source: <c>volnehod[N]</c> (the
    /// leave HOURS select) is never marked with a static <c>selected</c> attribute — its real current
    /// value is set client-side by an inline <c>onload="plnvolhod(N,&lt;hours&gt;,...)"</c> call, which a
    /// plain HTTP scrape (no JS execution) would otherwise miss entirely, silently submitting an empty
    /// value and WIPING OUT real already-recorded leave hours for that day. Every field this method
    /// doesn't intend to change is read from its own true current source (the <c>plnvolhod</c> call for
    /// hours, the select's own <c>&lt;option selected&gt;</c> for the leave code, the checkbox's own
    /// <c>checked</c> attribute) and re-submitted byte-for-byte as found — only <c>specsal[date.Day]</c>
    /// (max 20 chars, the form's own limit) is ever replaced.
    ///
    /// A day with no matching "planakci"-class row at all (every non-worked/grayed-out "planakcisns" day
    /// — confirmed against the real page: those literally have no &lt;input&gt;/&lt;select&gt; for that day,
    /// nothing to submit) returns <see cref="OpicentrumNotePushStatus.DayNotEditable"/> without attempting
    /// a write. After posting, the page is re-fetched and the target day's own specsal value is checked
    /// against what was just sent — real confirmation the write landed, not just that the HTTP call didn't
    /// throw.
    /// </summary>
    public async Task<OpicentrumNotePushResult> PushNoteAsync(DateOnly date, string? note, CancellationToken ct = default)
    {
        var usernameBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Username, ct);
        var passwordBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Password, ct);
        if (usernameBytes is null || passwordBytes is null)
            return new OpicentrumNotePushResult(OpicentrumNotePushStatus.NotConfigured, null);

        var username = Encoding.UTF8.GetString(usernameBytes);
        var password = Encoding.UTF8.GetString(passwordBytes);
        var targetNote = Truncate(note ?? string.Empty, 20);

        using var http = CreateSessionClient(BaseUrl);

        await LoginGate.WaitAsync(ct);
        try
        {
            var myName = await LoginAsync(http, username, password, ct);
            if (myName is null)
                return new OpicentrumNotePushResult(OpicentrumNotePushStatus.Failed, "Přihlášení do Opicentra se nezdařilo — zkontrolujte uživatelské jméno a heslo v Nastavení.");

            var html = await http.GetStringAsync($"pozadavky.php?akce=ukaz&rok={date.Year}&mesic={date.Month}", ct);
            var daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
            var formValues = new List<KeyValuePair<string, string>>();
            var targetDayEditable = false;

            for (var day = 1; day <= daysInMonth; day++)
            {
                var rowMatch = PozadavkyRowRegex(day, date.Month, date.Year).Match(html);
                if (!rowMatch.Success) continue; // "planakcisns" (non-worked) day — genuinely no fields to submit
                var row = rowMatch.Value;

                if (NpCheckedRegex(day).IsMatch(row))
                    formValues.Add(new($"np[{day}]", "1"));

                // True current hours value comes from the onload plnvolhod(day, hours, ...) call, NOT a
                // static <option selected> (there isn't one) — see this method's own remarks.
                var hoursMatch = PlnvolhodRegex(day).Match(row);
                formValues.Add(new($"volnehod[{day}]", hoursMatch.Success ? hoursMatch.Groups["hours"].Value : string.Empty));

                var codeMatch = KodvolnaSelectedRegex(day).Match(row);
                formValues.Add(new($"kodvolna[{day}]", codeMatch.Success ? WebUtility.HtmlDecode(codeMatch.Groups["code"].Value) : string.Empty));

                var isTargetDay = day == date.Day;
                if (isTargetDay) targetDayEditable = true;

                var specsalMatch = SpecsalValueRegex(day).Match(row);
                var currentNote = isTargetDay
                    ? targetNote
                    : specsalMatch.Success ? WebUtility.HtmlDecode(specsalMatch.Groups["value"].Value) : string.Empty;
                formValues.Add(new($"specsal[{day}]", currentNote));
            }

            if (!targetDayEditable)
                return new OpicentrumNotePushResult(OpicentrumNotePushStatus.DayNotEditable, "Tento den nemá na webu žádné políčko (nepracovní den) — poznámku sem nelze zapsat.");

            formValues.Add(new("ulozit", $"Změnit požadavky na {PozadavkyMonthNames[date.Month - 1]}"));

            using var content = new FormUrlEncodedContent(formValues);
            using var response = await http.PostAsync($"pozadavky.php?akce=uprav&mesic={date.Month:D2}&rok={date.Year}", content, ct);
            response.EnsureSuccessStatusCode();

            // Real confirmation, not just "the POST didn't throw" — re-fetch and check the target day's
            // own specsal actually reflects what was just sent (see this method's own remarks). Same
            // GET query-string form as the initial fetch above (matches the page's own <a href> links).
            var confirmHtml = await http.GetStringAsync($"pozadavky.php?akce=ukaz&rok={date.Year}&mesic={date.Month}", ct);
            var confirmRow = PozadavkyRowRegex(date.Day, date.Month, date.Year).Match(confirmHtml);
            var confirmedNote = confirmRow.Success ? SpecsalValueRegex(date.Day).Match(confirmRow.Value) : Match.Empty;
            var landed = confirmedNote.Success && WebUtility.HtmlDecode(confirmedNote.Groups["value"].Value) == targetNote;

            return landed
                ? new OpicentrumNotePushResult(OpicentrumNotePushStatus.Success, null)
                : new OpicentrumNotePushResult(OpicentrumNotePushStatus.Failed, "Odesláno, ale poznámka se na webu neobjevila — zkontrolujte to prosím ručně.");
        }
        catch (Exception ex)
        {
            return new OpicentrumNotePushResult(OpicentrumNotePushStatus.Failed, ex.Message);
        }
        finally
        {
            LoginGate.Release();
        }
    }

    // --- pozadavky.php (PushNoteAsync) — see that method's own remarks for why each of these reads
    // what it reads (particularly PlnvolhodRegex, not a static <option selected>, for the true hours value). ---

    private static Regex PozadavkyRowRegex(int day, int month, int year) => new(
        $@"<tr class=""planakci"" align=""center"">\s*<td>{day:D2}\.{month:D2}\.{year}</td>.*?</tr>",
        RegexOptions.Singleline);

    private static Regex NpCheckedRegex(int day) => new($@"name=""np\[{day}\]""[^>]*\schecked");

    private static Regex PlnvolhodRegex(int day) => new($@"plnvolhod\({day},(?<hours>[^,]*),");

    private static Regex KodvolnaSelectedRegex(int day) => new(
        $@"name=""kodvolna\[{day}\]""[^>]*>.*?<option selected>(?<code>[^<]*)</option>",
        RegexOptions.Singleline);

    private static Regex SpecsalValueRegex(int day) => new($@"name=""specsal\[{day}\]""[^>]*value=""(?<value>[^""]*)""");
}
