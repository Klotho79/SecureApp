# Self-service password-reset push + code-duplication cleanup, both uncommitted on top of the already-released 0.1.78

**Date:** 2026-12-27
**Status:** IN PROGRESS
**Bead(s):** none
**Epic:** none
**Chain:** `standalone-5983b693` seq `1`
**Parent:** none — first in chain
**Prior chain:** none — first in chain

---

## Reference Documents

- `CLAUDE.md` — AI collaboration rules: Claude Code is the only agent allowed to commit, never without explicit user authorization; update `AI_HANDOFF.md` after every task.
- `AI_PROJECT_CONTEXT.md` — project context doc, read-only reference, not touched this session.
- `AI_HANDOFF.md` — the project's own running changelog (reverse-chronological, one section per feature/release). This is the canonical detailed record of every feature below; this handoff summarizes and points into it rather than duplicating it wholesale. Its own top two sections (both still headed "NOT committed, NOT released") are the two bodies of work this handoff is about.

## The Goal

SecureApp is a .NET MAUI app (Android + Windows) used by hospital staff, with a relay backend (ASP.NET minimal API) on a Raspberry Pi mediating all device-to-device traffic. Two independent pieces of work landed in the working tree on top of the already-committed, already-released 0.1.78 (184): (1) making the existing admin-issued password-reset code delivery fully self-service by pushing the code straight to the person's own device(s) over the relay websocket instead of needing an admin to read it out by phone, and (2) a user-requested pass to remove mechanical code duplication introduced by (1) and already latent elsewhere in the relay and client Transport/Library layers — without changing any observable app behavior. Both are done and build-clean; neither is committed, released, or live-tested end-to-end.

## Where We Are

- Current branch: `design/unify-page-styles` — unrelated to either body of work below; flagged to the user before proceeding, user chose to continue on this branch anyway rather than branch separately.
- `git status -s` shows 19 tracked files modified + `AI_HANDOFF.md`; `git diff --stat` = 20 files changed, 337 insertions(+), 214 deletions(-). Two untracked items present but NOT part of this work and should not be swept into any commit: `SecureApp-win-x64-0.1.32.zip` (stray build artifact) and `plans/backups/` (unrelated backup dir).
- HEAD is `17a2118` ("Record 0.1.78 (184) release in AI_HANDOFF.md") — confirms 0.1.78 (style unification, widget fix, admin-issued password reset, idle logout, release channels) is already committed and released; everything described in this handoff is additional, later, still-uncommitted work layered on top of that release.
- **Self-service password-reset push** (relay): `Program.cs`'s `/password-reset/request` now mints the code immediately instead of waiting for an admin's "Vydat kód", and pushes a `"password-reset-code"` `WireFrame` to every device `GetDeviceIdsForEmail` finds for that e-mail. New guarded-`ALTER` column `password_reset_requests.push_delivered` (`RelayDatabase.cs`) records only whether there was anywhere to push to — not a delivery receipt.
- **Self-service password-reset push** (client): `WireFrame.cs` gained 3 fields (`PasswordResetProfileName`, `PasswordResetCode`, `PasswordResetExpiresAtUtc`); `IMessageTransport.PasswordResetCodeReceived` + `WebSocketMessageTransport` wiring; `App.xaml.cs` subscribes and calls `OnPasswordResetCodeReceivedAsync`; `NotificationPublisher.PublishPasswordResetCodeAsync` shows a native OS notification + Notification Hub row ("Obnova hesla", Important) the instant the frame arrives, regardless of which profile is open.
- Admin fallback kept deliberately (user's explicit call): Nastavení → Admin → Členové → "Zapomenutá hesla" still lists every open request and can still "Vydat kód"/"Zamítnout" by hand. `SyncPasswordResetsAsync` (`SettingsViewModel.PasswordResets.cs`) now only raises the admin notification when `PushDelivered` is false.
- Domain `PasswordResetRequest` and relay's `PasswordResetSummary` both gained `PushDelivered`, threaded through `HttpRelayAdminService` and `SettingsPage.xaml`'s list text ("kód poslán na telefon automaticky" vs. "žádné spárované zařízení, zavolejte").
- **Duplication cleanup #1 (relay)**: the password-reset push's own "deliver live or queue to outbox" logic duplicated the `/ws` loop's existing local function almost line for line. Unified into one top-level `DeliverOrQueueAsync(Guid recipientId, WireFrame frame, RelayDatabase db, ConnectionRegistry registry, string reason)` — `reason` only labels the stale-connection-recovery log ("live delivery" vs. "password-reset push"). All 4 call sites (3 in `/ws`, 1 for password-reset) now go through it.
- **Duplication cleanup #2 (relay)**: the "fire-and-forget: push a frame to a set of device ids" idiom, repeated 4× verbatim for `announcements-changed`/`board-changed`/`duty-changed`/`plain-chat-changed`, pulled into one `BroadcastFireAndForget(ConnectionRegistry registry, string json, IEnumerable<Guid> targets)`.
- **Duplication cleanup #3 (client)**: 6 of 13 `Http*Service` classes (`HttpAnnouncementService`, `HttpPersonInviteService`, `HttpPlainChatService`, `HttpPiccRosterService`, `HttpRemoteConfigService`, `HttpCmsAnnotationService`) still carried their own `HttpClient`/`HttpJsonOptions`/constructor boilerplate that `RelayServiceBase` (added 2026-11-14 for exactly this) already covers, while their siblings had already migrated. All 6 now inherit `RelayServiceBase`; every per-call status-code check and Czech error message preserved verbatim — only plumbing deduplicated. `HttpPlainChatService` deliberately kept its own extra `_uploadClient` (5-min timeout, attachments) alongside the inherited normal-timeout client — a genuinely separate concern, not duplication, so left alone.
- Build verification done for BOTH bodies of work together (they're the same uncommitted tree): relay `dotnet build` 0 errors; Windows Presentation (`net10.0-windows10.0.19041.0`) 0 errors, only the 2 pre-existing unrelated `CmsImageProcessor.cs` CS0618 warnings; Android (`net10.0-android`) 0 errors, 125 warnings, all verified pre-existing CA1416 platform-availability warnings in unrelated files (`MauiProgram.cs`, `UpdateDownloadService.cs`, `RelayConnectionService.cs`, `NativeNotificationService.cs`, `BackupFileSaver.cs`, `MainActivity.cs`, `DocumentRenderingService.cs`).
- No live test of the self-service push itself has been run: not the live-connected case, not the offline-then-reconnect outbox case, not the no-matching-device case, not the receiving-side notification rendering, not a real end-to-end reset on a real profile. The dedup cleanup is refactor-only (same call sites, same logic) layered on top of untested new code, so its own correctness rides on the password-reset feature's own correctness, not independently re-verified beyond "still compiles, still builds the same call graph."

## What We Tried (Chronological)

1. **Password-reset delivery channel choice (2026-12-26).** Considered e-mail: ruled out, no SMTP account exists and sending from the Pi's own residential IP would land in spam / get blocked. Considered a web link: ruled out, would need Android/Windows deep-linking into the app, which this design has avoided entirely so far. Settled on pushing over the same relay websocket chat already uses — "skoro všichni mají appku i na mobilu" per the user — zero new infra (no mailbox, no SMTP, no new screens).
2. **Duplication audit scope (2026-12-26/27).** Given 649 `.cs` files, did not attempt an exhaustive line-by-line scan. Targeted two things instead: (a) the just-added password-reset push code, likely to duplicate an existing relay pattern — it did; (b) whether the existing `RelayServiceBase` convention (built 2026-11-14 specifically to kill `Http*Service` boilerplate duplication) was being applied consistently across its natural target classes — it wasn't, 6 of 13 had not migrated. Also checked the 78 ViewModel files for the same kind of drift: found already unified (all use CommunityToolkit.Mvvm's `ObservableObject` consistently) — no changes made there.
3. **Equivalence verification before applying each fix.** For `DeliverOrQueueAsync`: confirmed both original implementations had byte-for-byte-equivalent logic (serialize → try live send → drop if recipient unknown → pairing-specific supersede → enqueue outbox → recover stale connection), differing only in frame-construction call site and the log `reason` string — so generalizing changes nothing observable. For the 6 `Http*Service` migrations: confirmed `RelayServiceBase.HttpJsonOptions` uses the identical `new(JsonSerializerDefaults.Web)` every removed local field used, and that its `CreateRequestAsync`/`GetJsonAsync` perform the exact same `RelayHttp.CreateAuthorizedRequestAsync` + `JsonContent.Create`/`EnsureSuccessStatusCode` steps each class did by hand.
4. **Self-caught slip, no build break.** While rewriting `HttpPlainChatService.cs`, the private `ReadAsync<T>` helper was accidentally written as an instance method instead of the original's `static`. Caught by self-review before any build was run (not a functional bug — the method only touches the inherited static `HttpJsonOptions` field — but an unintended deviation); fixed via a targeted `Edit` restoring `static`.
5. **Scope/branch mismatch flagged, user chose to proceed anyway.** Pointed out that the live branch (`design/unify-page-styles`) is about UI style unification, unrelated to either the password-reset feature or the dedup cleanup, and that there's also the earlier-uncommitted password-reset feature sitting in the same working tree. Raised as a reason to consider a separate branch; user's answer ("Oprav všechny 3 (doporučeno)") authorized proceeding with all 3 dedup fixes immediately, without addressing the branch question — so it remains open, see Open Questions.

## Key Decisions

- **One reset flow covers both the PC profile password and the account password** (decision predates this session, from the original 2026-12-20 password-reset feature, still load-bearing here): the profile password is only a local gate, the profile's vault holds the identity, so the account backup is simply re-encrypted under the new password. Re-affirmed, not revisited, while building the self-service push on top.
- **Push, not e-mail/SMS/deep-link**, for code delivery — see "What We Tried" #1. Rejected alternatives: e-mail (no SMTP, spam risk), SMS (needs a paid gateway), web link (needs deep-linking infra this app has deliberately avoided).
- **Admin manual issue stays as a fallback, not removed** — explicit user instruction ("Zachovat jako zálohu"). The self-service push is additive: it changes when the admin gets bothered (only on `PushDelivered == false`), not whether the manual path still exists.
- **`HttpPlainChatService._uploadClient` was NOT folded into `RelayServiceBase`** — recognized as a genuinely distinct 5-minute-timeout HttpClient for attachment transfers, not duplicated boilerplate. Kept as the subclass's own field; only the normal-timeout client/vault/transportSettings/constructor plumbing was deduplicated via inheritance. Matches the user's explicit constraint that no app functionality may change or disappear.
- **Did not resolve the branch mismatch** — raised to the user, user chose to keep working on `design/unify-page-styles` rather than pause to branch separately. This is a live open item, not a closed decision (see Open Questions).
- **Did not commit anything this session** — per `CLAUDE.md`'s hard rule and the standing practice this project follows: committing requires explicit user authorization, which was not given for either body of work described here (the user's only authorization was "fix all 3 duplications", not "commit").

## Evidence & Data

**`git diff --stat` (working tree vs. HEAD `17a2118`):**

| File | +/- |
|---|---:|
| `AI_HANDOFF.md` | +19 |
| `relay/SecureApp.Relay/Contracts.cs` | +1/-1 |
| `relay/SecureApp.Relay/Program.cs` | +86/-43 |
| `relay/SecureApp.Relay/RelayDatabase.cs` | +37/-1 |
| `src/SecureApp.Domain/Interfaces/Services/IMessageTransport.cs` | +3 |
| `src/SecureApp.Domain/ValueObjects/PasswordResetRequest.cs` | +2/-1 |
| `src/SecureApp.Domain/ValueObjects/WireFrame.cs` | +18/-2 |
| `src/SecureApp.Presentation/App.xaml.cs` | +41/-2 |
| `src/SecureApp.Presentation/Configuration/HttpRemoteConfigService.cs` | +9/-10 |
| `src/SecureApp.Presentation/Library/HttpCmsAnnotationService.cs` | +23/-34 |
| `src/SecureApp.Presentation/Notifications/NotificationPublisher.cs` | +26/-3 |
| `src/SecureApp.Presentation/Transport/HttpAnnouncementService.cs` | +16/-22 |
| `src/SecureApp.Presentation/Transport/HttpPersonInviteService.cs` | +14/-16 |
| `src/SecureApp.Presentation/Transport/HttpPiccRosterService.cs` | +19/-23 |
| `src/SecureApp.Presentation/Transport/HttpPlainChatService.cs` | +21/-22 |
| `src/SecureApp.Presentation/Transport/HttpRelayAdminService.cs` | +2/-2 |
| `src/SecureApp.Presentation/Transport/PasswordResetClient.cs` | +5/-3 |
| `src/SecureApp.Presentation/Transport/WebSocketMessageTransport.cs` | +5 |
| `src/SecureApp.Presentation/ViewModels/SettingsViewModel.PasswordResets.cs` | +11/-3 |
| `src/SecureApp.Presentation/Views/SettingsPage.xaml` | +4/-1 |
| **Total** | **337/-214, 20 files** |

**Build results (this session, all three targets, same working tree):**

| Target | Errors | Warnings | Notes |
|---|---:|---:|---|
| `relay/SecureApp.Relay/SecureApp.Relay.csproj` (Debug) | 0 | 0 | 11.54 s |
| Presentation `net10.0-windows10.0.19041.0` (Debug) | 0 | 2 | Both pre-existing, `CmsImageProcessor.cs` CS0618, unrelated to this session's files |
| Presentation `net10.0-android` (Debug) | 0 | 125 | All pre-existing CA1416, none in any of the 6 touched Transport/Library/Configuration files |

**Recent commit history (`git log --oneline -20`, most recent first) — for orientation, none of this session's own work appears here yet:**

```
17a2118 Record 0.1.78 (184) release in AI_HANDOFF.md
6d5168e Release 0.1.78 (184): style unification, widget fix, password reset, idle logout, release channels
2f66e08 Open the UI style/density/layout switcher to every role, theme the Shell
9667c62 Add PC idle auto-logout and harden the Windows update helper
a76f5b8 Add forgotten-password reset with an admin-issued one-time code
11186ac Add staged self-update release channels: dev / early / stable
a1f9d82 Fix: widget never refreshed Robotická operativa cache for passive Modifier devices
```

**0.1.78 (184) release artifact baselines** (for context — this is the release the current uncommitted work sits on top of, not this session's own output): APK 45,216,254 B (1,726 entries, arm64-v8a, signer `6e75392845b5a2916b906cae647b5e053867a42fb6ff4f494329ebf20341b27c`); Windows zip 68,060,386 B (213 entries, baked `0.1.78.184`).

## Code Analysis

- `DeliverOrQueueAsync(Guid recipientId, WireFrame frame, RelayDatabase db, ConnectionRegistry registry, string reason)` — new shared top-level function in `relay/SecureApp.Relay/Program.cs`, placed just after `IsAdminOrModifier`. Serialize → `registry.TrySendAsync` → if it fails, drop silently when `!db.DeviceExists(recipientId)` → if `frame.Type == "pairing-deliver"`, call `db.SupersedeQueuedPairingFrames` → `db.EnqueueOutbox` → `registry.RecoverStaleConnection(recipientId, reason)`.
- `BroadcastFireAndForget(ConnectionRegistry registry, string json, IEnumerable<Guid> targets)` — `_ = Task.Run(async () => { foreach (var target in targets) await registry.TrySendAsync(target, json); })`. Used by `announcements-changed`, `board-changed`, `duty-changed`, `plain-chat-changed`.
- `RelayServiceBase` (`src/SecureApp.Presentation/Transport/RelayServiceBase.cs`, added 2026-11-14, unchanged this session): `protected static readonly JsonSerializerOptions HttpJsonOptions`; `protected ISecureVaultKeyStore Vault`; `protected ITransportSettingsRepository TransportSettings`; `protected HttpClient Http`; ctor `RelayServiceBase(vault, transportSettingsRepository, TimeSpan? timeout = null)`; `CreateRequestAsync(HttpMethod, string path, object? jsonBody, CancellationToken)`; `GetJsonAsync<T>(path, ct, notFoundAsDefault=false)`; `SendOrThrowAsync`; `TrySendAsync`. Now inherited by all 13 `Http*Service` classes (was 4 before this session: `HttpContactDirectoryService`, `HttpDocumentDownloadLogService`, `HttpCommunityBoardService`, `HttpNoticeService`).
- `GetDeviceIdsForEmail` (relay) — the trust anchor the push reuses: same `activation_requests.assigned_device_id` + `device_emails` lookup `HasApprovedDeviceForEmail` already used for the original admin-issued flow. No new identity check introduced by the self-service push.
- `password_reset_requests.push_delivered` — new column, guarded `ALTER TABLE`, boolean-ish int, records whether `GetDeviceIdsForEmail` returned anything to push to, not a delivery confirmation.

**`DeliverOrQueueAsync`, in full (primary evidence — the shared function both the `/ws` loop and the password-reset push now call):**

```csharp
static async Task DeliverOrQueueAsync(Guid recipientId, WireFrame frame, RelayDatabase db, ConnectionRegistry registry, string reason)
{
    var json = RelayProtocol.Serialize(frame);
    if (await registry.TrySendAsync(recipientId, json))
        return;
    if (!db.DeviceExists(recipientId))
        return;
    if (frame.Type == "pairing-deliver" && frame.SenderDeviceId is { } inviteSender)
        db.SupersedeQueuedPairingFrames(recipientId, inviteSender);
    db.EnqueueOutbox(recipientId, json);
    registry.RecoverStaleConnection(recipientId, reason);
}
```

## Files Changed

### Relay
- `relay/SecureApp.Relay/Program.cs` — `DeliverOrQueueAsync` + `BroadcastFireAndForget` extracted; 4 broadcast call sites and 4 deliver-or-queue call sites updated to use them; `/password-reset/request` now pushes immediately instead of waiting for admin issue.
- `relay/SecureApp.Relay/RelayDatabase.cs` — new `password_reset_requests.push_delivered` column + its read/write paths.
- `relay/SecureApp.Relay/Contracts.cs` — `PasswordResetSummary` gained `PushDelivered`.

### Client — Transport/Library/Configuration (dedup migration + push wiring)
- `src/SecureApp.Presentation/Transport/HttpAnnouncementService.cs`, `HttpPersonInviteService.cs`, `HttpPiccRosterService.cs`, `HttpPlainChatService.cs`, `Configuration/HttpRemoteConfigService.cs`, `Library/HttpCmsAnnotationService.cs` — migrated to `RelayServiceBase`, no behavior change.
- `src/SecureApp.Presentation/Transport/PasswordResetClient.cs` — unchanged behavior, minor signature follow-through for `PushDelivered`.
- `src/SecureApp.Presentation/Transport/HttpRelayAdminService.cs` — threads `PushDelivered` through to the admin list.
- `src/SecureApp.Presentation/Transport/WebSocketMessageTransport.cs` — raises `PasswordResetCodeReceived`.
- `src/SecureApp.Domain/Interfaces/Services/IMessageTransport.cs` — new `PasswordResetCodeReceived` event.
- `src/SecureApp.Domain/ValueObjects/WireFrame.cs` — 3 new fields for the password-reset-code frame.
- `src/SecureApp.Domain/ValueObjects/PasswordResetRequest.cs` — `PushDelivered` field.

### Client — notification/UI plumbing
- `src/SecureApp.Presentation/App.xaml.cs` — subscribes to `PasswordResetCodeReceived`, `OnPasswordResetCodeReceivedAsync`.
- `src/SecureApp.Presentation/Notifications/NotificationPublisher.cs` — `PublishPasswordResetCodeAsync`.
- `src/SecureApp.Presentation/ViewModels/SettingsViewModel.PasswordResets.cs` — admin notification only fires when `PushDelivered` is false.
- `src/SecureApp.Presentation/Views/SettingsPage.xaml` — admin list text reflects push-delivered vs. no-device-found.

### Docs
- `AI_HANDOFF.md` — two new top sections documenting both bodies of work (both still marked NOT committed / NOT released / relay NOT deployed).

## User Feedback & Preferences

- "Projdi kod a zjisti zda jsou v nem nejake zbytecne duplicity kodu co by se daly sjednotit a zkratit kod bez toho aby se zmenily nebo vypadly nejake fce apky" — explicit constraint: dedup is fine, behavior change is not, ever.
- "Oprav všechny 3 (doporučeno)" — chosen over "just report the findings" when asked; the user wanted the fixes applied immediately, in the same session, not deferred.
- "skoro všichni mají appku i na mobilu" — the reasoning the user gave for why a websocket push (vs. e-mail/SMS) covers almost everyone with zero new infra.
- "Zachovat jako zálohu" — explicit instruction to keep the admin manual-issue path as a fallback when adding the automatic push, not replace it.
- Standing rules re-confirmed as still in force this session (from memory, not re-stated by the user this time but actively followed): always write to the user in Czech; never commit without explicit authorization; batch builds rather than building after every small fix; protect the Claude Code login on this PC (never touch anything but SecureApp processes); "Uspi pc" is executed with a short delay as the very last step, not instantly.

## Where We're Going

1. Get the user's explicit go-ahead on whether/when to commit either body of work (password-reset push feature, dedup cleanup) — currently NOT authorized.
2. Resolve the branch mismatch: decide whether this work should move to its own branch before committing, or whether `design/unify-page-styles` is being repurposed as a general integration branch — currently unresolved, was raised once and not pressed further.
3. Before any release: run at least one real end-to-end test of the self-service push (two real devices under the same approved e-mail, including the offline/outbox path) — explicitly flagged as not yet done anywhere in `AI_HANDOFF.md`.
4. If/when committed: relay needs a redeploy (new `password_reset_requests.push_delivered` column + new push logic) before any client can exercise the new behavior for real — follow the existing redeploy pattern (`~/relay.db3.pre-<ver>` backup + image tag) used for every prior release.
5. Clean up or explicitly ignore the two untracked stray items (`SecureApp-win-x64-0.1.32.zip`, `plans/backups/`) before any `git add` sweep, so they don't get committed by accident.

## Risks & Blockers

- **No live test of the new push path at all** — every failure mode (device offline then reconnects within the 30-min code window, no device at all for the e-mail, multiple devices for one e-mail) is currently only reasoned-about, not observed.
- **Branch mismatch compounds over time** — `design/unify-page-styles` now carries 3 unrelated bodies of work (style unification already released in it via 0.1.78, plus this session's two). Delaying the branch decision makes untangling harder the longer it's deferred.
- **Dedup cleanup rides on untested new code** — `DeliverOrQueueAsync`'s correctness for the "password-reset push" call site specifically has never been exercised; the refactor is sound by code-reading equivalence, not by a passing test of that exact path.
- **Version-compatibility rule applies to the relay change** (standing project rule, memory `feedback-version-compatibility`): every running app version — dev/early/stable channels, old and new mid-rollout — must stay compatible with the same relay at once. The new `password_reset_requests.push_delivered` column and the immediate-push behavior must stay additive so an old client talking to a redeployed relay doesn't break; not yet explicitly re-checked against this rule for this specific change, though the pattern (new nullable/defaulted column, old endpoint shape otherwise unchanged) matches how every prior relay change in `AI_HANDOFF.md` was done.
- **78 ViewModel files were checked for the same kind of drift as the `Http*Service` classes and found already clean** (all consistently use CommunityToolkit.Mvvm's `ObservableObject`) — not a risk, recorded here so the next session doesn't re-check it.

## Open Questions

- Should the branch be split now (before commit) or after? Not decided — only raised.
- Does the user want to commit the dedup cleanup and the password-reset-push feature as one commit or two? Not asked yet.
- Is a live two-device round-trip test something to do before or after commit/release? Not asked yet.

## Quick Start for Next Session

```bash
# Restore context
cat "H:\Visual Studio\C#\Aplikace\AI_HANDOFF.md" | head -70   # top two sections are this work
cat "H:\Visual Studio\C#\Aplikace\plans\handoffs\HANDOFF_standalone-5983b693_password-reset-cleanup_2026-12-27.md"

# Current branch / diff state
$git = "C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\CommonExtensions\Microsoft\TeamFoundation\Team Explorer\Git\cmd\git.exe"
& $git status -s
& $git diff --stat

# Key files to read first
relay/SecureApp.Relay/Program.cs          # DeliverOrQueueAsync, BroadcastFireAndForget, /password-reset/request
src/SecureApp.Presentation/Transport/RelayServiceBase.cs
src/SecureApp.Presentation/App.xaml.cs    # OnPasswordResetCodeReceivedAsync
src/SecureApp.Presentation/Notifications/NotificationPublisher.cs

# Verify current state (builds already confirmed clean this session — re-run if anything changed)
dotnet build "relay\SecureApp.Relay\SecureApp.Relay.csproj" -c Debug
dotnet build "src\SecureApp.Presentation\SecureApp.Presentation.csproj" -f net10.0-windows10.0.19041.0 -c Debug

# Next action
Ask the user: commit authorization + branch decision (see Open Questions) before touching anything further.
```

## Session Closed

**Closed at:** 2026-12-27
**Commit:** `1f55b61` (branch `design/unify-page-styles`)
**Session status:** Handed off to next session. Branch-mismatch and live-test questions from "Open Questions" are still open — not resolved by this commit.
