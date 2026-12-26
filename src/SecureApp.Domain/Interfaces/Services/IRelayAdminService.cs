using SecureApp.Domain.ValueObjects;

namespace SecureApp.Domain.Interfaces.Services;

/// <summary>
/// Lets a device whose local <see cref="SecureApp.Domain.Enums.Role"/> is Admin mint relay invite
/// codes, manage registered devices, and request a redeploy in-app, instead of the relay operator
/// having to SSH into the Pi and run curl by hand. The relay's admin secret
/// (<c>SECUREAPP_RELAY_ADMIN_SECRET</c>) is deliberately NEVER persisted anywhere on this device
/// (2026-09-07, the user's own explicit call after reviewing the original persisted-secret design:
/// even OS-backed secure storage only protects against someone without this device's own login —
/// not against anything already running under it) — every method here takes it as a plain
/// parameter, supplied fresh by the caller (<c>SettingsViewModel</c>'s <c>AdminSecretInputText</c>,
/// re-typed before each admin action and cleared right after) for that one call only.
/// </summary>
public interface IRelayAdminService
{
    /// <summary>Mints a fresh invite code good for <paramref name="validForMinutes"/> minutes.</summary>
    Task<(string InviteCode, DateTimeOffset ExpiresAtUtc)> CreateInviteAsync(Uri endpoint, string adminSecret, string? displayNameHint, int validForMinutes, CancellationToken ct = default);

    /// <summary>
    /// Asks the relay to rebuild and restart itself from whatever code a prior <c>git push</c>
    /// already checked out on the Pi (this call carries no code, just the request) — see
    /// <c>relay/ops/README.md</c> for the full pipeline. Returns once the relay has queued the
    /// request; the actual rebuild happens out-of-band on the Pi's host, not synchronously here.
    /// </summary>
    Task RequestDeployAsync(Uri endpoint, string adminSecret, CancellationToken ct = default);

    /// <summary>Every registered device with its directory staleness + pending-outbox depth (2.1, 2026-09-17) — see <see cref="ValueObjects.RegisteredDevice"/>'s own remarks. Lets an admin actually see a ghost identity forming instead of only discovering it mid-incident.
    /// 2026-10-17, user's own ask: no longer takes the admin secret — the relay now accepts this device's own auth as long as its assigned role is Admin (see <c>Program.IsAdminAuthorizedOrAdminDevice</c>'s own remarks); only the WRITE calls below still take <c>adminSecret</c>.</summary>
    Task<IReadOnlyList<RegisteredDevice>> GetRegisteredDevicesAsync(Uri endpoint, CancellationToken ct = default);

    /// <summary>Deregisters a device entirely — deletes its credential, its directory entry, and purges its stuck outbox queue (see <c>RelayDatabase.DeregisterDevice</c>'s own remarks). Idempotent: deregistering an already-gone device is not an error.</summary>
    Task DeregisterDeviceAsync(Uri endpoint, string adminSecret, Guid deviceId, CancellationToken ct = default);

    /// <summary>Who was removed from the community, newest first (2026-11-23) — from the admin's own device, no admin secret. Feeds "Pozvat znovu".</summary>
    Task<IReadOnlyList<RemovedMember>> GetRemovedMembersAsync(Uri endpoint, CancellationToken ct = default);

    /// <summary>Takes a person off the removed list (invited again, or no longer relevant).</summary>
    Task ForgetRemovedMemberAsync(Uri endpoint, long removedMemberId, CancellationToken ct = default);

    /// <summary>
    /// Deletes the password-protected backups (identity and encrypted-chat history) that devices of <paramref name="email"/> made, for
    /// a member who lost the password. Returns how many were removed. Destructive — needs the admin secret.
    /// </summary>
    Task<int> ResetAccountBackupsAsync(Uri endpoint, string adminSecret, string email, CancellationToken ct = default);

    /// <summary>The newest lines of one device's uploaded app log (2026-09-26) — <paramref name="kind"/> is "errors" or "metrics"; oldest-first.</summary>
    Task<IReadOnlyList<string>> GetDeviceAppLogAsync(Uri endpoint, string adminSecret, Guid deviceId, string kind, int limit = 300, CancellationToken ct = default);

    /// <summary>
    /// New-member onboarding (2026-09-23, user's own ask: "apka sama... předala kódy" — a brand-new
    /// member has no network access at all, so someone already inside needs to mint them a WireGuard
    /// peer before anything else the app does is reachable). Creates a fresh wg-easy client named
    /// <paramref name="memberName"/> and returns its raw WireGuard <c>.conf</c> text — the caller
    /// renders its own QR from it (same <c>QrImageGenerator</c> already used for the SecureApp-
    /// download QR), never round-tripping wg-easy's own SVG QR format. The relay's own wg-easy
    /// credential never reaches this device at all — only the resulting config text does.
    ///
    /// 2026-10-07: also returns a short-lived, one-time <c>PickupCode</c> (null only if the relay
    /// somehow failed to mint one without erroring) redeemable at the relay's public
    /// <c>GET /onboarding/pickup/{code}</c> with NO admin secret at all — see
    /// <c>relay/ops/new-pc-onboarding.bat</c>'s own remarks. Lets a non-admin colleague self-onboard
    /// a brand-new PC with just that code, never this device's admin secret and never a .conf file
    /// handed over directly.
    ///
    /// 2026-10-14: <paramref name="role"/> (optional) is the role the admin already decided for this
    /// not-yet-existing member — parked on the relay (<c>pending_member_roles</c>) and applied the
    /// moment their device actually registers, so the admin doesn't need a separate later visit to
    /// "Správa členů" for the common case. Null leaves it unmanaged, same as before this existed.
    /// </summary>
    Task<(string ConfigurationText, string? PickupCode)> CreateWireGuardClientAsync(Uri endpoint, string adminSecret, string memberName, Enums.Role? role = null, CancellationToken ct = default);

    /// <summary>Every member with their admin-assigned role + hidden tabs (2026-09-24) — the data behind the "Správa členů" screen.
    /// 2026-10-17, user's own ask: no longer takes the admin secret, same reasoning as <see cref="GetRegisteredDevicesAsync"/> above.</summary>
    Task<IReadOnlyList<ManagedDevice>> GetManagedDevicesAsync(Uri endpoint, CancellationToken ct = default);

    /// <summary>Sets one member's role, which tabs they may not see, whether they may review Document Library submissions (2026-10-01), and (2026-10-12) whether they're on the PICC team. A null <paramref name="role"/> hands the role decision back to that device; <paramref name="hiddenTabs"/> is the full set of AppShell preference keys to hide; a null <paramref name="isDocumentReviewer"/>/<paramref name="isPiccTeam"/> leaves that capability unchanged.</summary>
    Task SetDevicePolicyAsync(Uri endpoint, string adminSecret, Guid deviceId, Enums.Role? role, IReadOnlyList<string> hiddenTabs, bool? isDocumentReviewer = null, bool? isPiccTeam = null, CancellationToken ct = default);

    /// <summary>Document-download audit log search (2026-09-30) — <paramref name="query"/> matches a document's title as a substring, case-insensitive; null/empty returns every logged download, newest first. See <see cref="ValueObjects.DocumentDownloadEntry"/>'s own remarks.</summary>
    Task<IReadOnlyList<ValueObjects.DocumentDownloadEntry>> SearchDocumentDownloadsAsync(Uri endpoint, string adminSecret, string? query, CancellationToken ct = default);

    /// <summary>Document Library approval-decision audit log search (2026-10-01) — <paramref name="query"/> matches a document's title as a substring, case-insensitive; null/empty returns every logged review decision, newest first. The approval-workflow twin of <see cref="SearchDocumentDownloadsAsync"/>.</summary>
    Task<IReadOnlyList<ValueObjects.LibraryDocumentReviewEntry>> SearchLibraryDocumentAuditAsync(Uri endpoint, string adminSecret, string? query, CancellationToken ct = default);

    /// <summary>New members waiting for approval (2026-11-18) — from the admin's own device, no admin secret.</summary>
    Task<IReadOnlyList<ValueObjects.AccessRequest>> GetPendingAccessRequestsAsync(Uri endpoint, CancellationToken ct = default);

    /// <summary>Lets the new member in with <paramref name="role"/> — Modifier, Viewer or Redaktor; the relay refuses Admin.</summary>
    Task ApproveAccessRequestAsync(Uri endpoint, Guid requestId, Enums.Role role, CancellationToken ct = default);

    Task RejectAccessRequestAsync(Uri endpoint, Guid requestId, CancellationToken ct = default);

    /// <summary>Members who forgot their password and wait for a one-time code (2026-12-20) — from the admin's own device.</summary>
    Task<IReadOnlyList<ValueObjects.PasswordResetRequest>> GetPendingPasswordResetsAsync(Uri endpoint, CancellationToken ct = default);

    /// <summary>Issues a new 8-digit one-time code (30 min, 5 tries) for the request; the admin dictates it to the person.</summary>
    Task<ValueObjects.PasswordResetCode> IssuePasswordResetCodeAsync(Uri endpoint, Guid requestId, CancellationToken ct = default);

    Task RejectPasswordResetAsync(Uri endpoint, Guid requestId, CancellationToken ct = default);
}
