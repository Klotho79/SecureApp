namespace SecureApp.Relay;

public sealed record CreateInviteRequest(string? DisplayNameHint, int ValidForMinutes = 60);
public sealed record CreateInviteResponse(string Code, DateTimeOffset ExpiresAtUtc);

public sealed record CreateDeviceRequest(string DisplayName);

/// <summary>RecoveryToken (2026-11-03, public-HTTPS security audit) — a fresh, one-time, high-entropy token minted alongside every device secret, stored by the client and presented to /self-register the NEXT time it needs to recover (see device_recovery_tokens' own schema remarks). Never reused across the two calls — SelfRegisterRequest consumes the old one and this response always carries its replacement.</summary>
public sealed record DeviceCredentialResponse(Guid DeviceId, string Secret, string RecoveryToken);

/// <summary>/self-register's own request (2026-11-03) — distinct from <see cref="CreateDeviceRequest"/> (still used by /admin/devices, which needs no recovery token: the admin secret is its own credential) because this is the one call a stranger with no prior relationship to this relay could otherwise reach for free.</summary>
public sealed record SelfRegisterRequest(string DisplayName, string? RecoveryToken);

/// <summary>POST /me/recovery-token — a token for a device that registered before tokens existed.</summary>
public sealed record RecoveryTokenResponse(string RecoveryToken);

/// <summary>Self-update manifest (2026-09-23) — written by /admin/upload/android, read by the app's own update check via /download/android/version. VersionCode is the Android versionCode (ApplicationVersion in the .csproj) — the actual number compared to decide "is there something newer", VersionName is just the human-readable display string.</summary>
public sealed record UpdateManifest(int VersionCode, string VersionName, DateTimeOffset ReleasedAtUtc);

/// <summary>Windows delta update (2026-10-14) — the client POSTs the relative paths (from /download/windows/manifest) whose local hash didn't match, see /download/windows/delta's own remarks.</summary>
public sealed record WindowsDeltaRequest(string[]? Paths);

/// <summary>New-member WireGuard onboarding (2026-09-23) — see /admin/wireguard/clients' own remarks. Role (2026-10-14) is the admin's role choice for this not-yet-existing member, parked in pending_member_roles and applied the moment their device actually registers — null leaves it unmanaged, same as today.</summary>
public sealed record CreateWireGuardClientRequest(string Name, int? Role = null);

/// <summary>
/// PickupCode (2026-10-07) is additive, default-valued so the one existing call site didn't need
/// updating for its own sake — a short-lived, one-time code redeemable at
/// GET /onboarding/pickup/{code} with NO admin secret at all, so a non-admin colleague can fetch
/// this exact same ConfigurationText themselves via new-pc-onboarding.bat without ever holding
/// admin credentials or being handed a .conf file directly. Null only if wireguard_pickup_codes
/// insertion somehow failed without throwing - never expected in practice.
/// </summary>
public sealed record WireGuardClientResponse(string ConfigurationText, string? PickupCode = null);

/// <summary>Vestavěný tunel (2026-10-31, VPN_EMBED_PLAN.md) — POST /device/wireguard/config vrací appce rovnou tohle, authentizovaně přes její vlastní X-Device-Id/X-Device-Secret, žádný admin secret ani pickup kód (na rozdíl od <see cref="WireGuardClientResponse"/>, co je pro lidmi zprostředkované onboardingy).</summary>
public sealed record DeviceWireGuardConfigResponse(string ConfigurationText);

/// <summary>Shape of wg-easy's own GET /api/wireguard/client response — only the fields this relay actually reads (id, to fetch the configuration afterward; createdAt, to identify the just-created client). Not the full wg-easy client shape.</summary>
public sealed record WgEasyClient(string Id, string Name, DateTimeOffset CreatedAt);

public sealed record RegisterRequest(string InviteCode, string DisplayName);

// --- Activation requests (2026-09-06) — replaces the invite-code hand-off above for a new device
// joining the community. Instead of an admin minting a code that then has to travel out-of-band
// (SMS/WhatsApp/in person) to the new device, the new device sends the admin a request directly
// (name + email + a short fingerprint of its own identity key) and the admin approves it in-app —
// see IRelayAdminService/IMessageTransport's own remarks for the full flow. The old invite-code
// endpoints above are left in place, unused by the app now, rather than removed — no harm in a
// server-side path nothing calls, and it stays available as a manual curl fallback per
// relay/ops/README.md if this flow is ever unreachable.

/// <summary>AppBuildSecret (2026-11-03, public-HTTPS security audit) — a constant compiled into the app, required only when the relay is configured with SECUREAPP_APP_BUILD_SECRET. Replaces "reachable on the VPN/LAN" with "holds a genuine build of this app" as the gate once the relay stops being LAN/VPN-only — the SAME security tier this endpoint always had (anyone who ever gets the install file could call it, a deliberate 2026-09-19 tradeoff, see this file's own remarks below), not a stronger one. Optional/null when the relay isn't configured with the env var, so an existing VPN-only deployment is unaffected.</summary>
public sealed record CreateActivationRequestRequest(string DisplayName, string Email, string KeyFingerprint, string? AppBuildSecret = null, string? InviteToken = null, string? AccountProof = null);
// AccountProof (2026-11-22, Verze B): SHA-256(e-mail + account password) — the key the person's identity backup is stored under. A further device of an already-known e-mail is approved on the spot ONLY with a proof matching a backup that e-mail's own device uploaded; without it the request waits for an admin like a new e-mail does.

// Person invitations (2026-11-21) — see RelayDatabase's person_invites remarks. An admin names the person, the relay
// returns the token the app turns into a link/QR; the invited device presents it in its activation request.
public sealed record CreatePersonInviteRequest(string DisplayName, string Email, int ValidForHours = 72, int Role = 1);
public sealed record PersonInviteResponse(string Token, DateTimeOffset ExpiresAtUtc);
public sealed record PersonInvitePeekResponse(string DisplayName, string Email, DateTimeOffset ExpiresAtUtc);
public sealed record CreateActivationRequestResponse(Guid RequestId);

/// <summary>Polled by the still-unregistered device. Once <c>Status</c> is "Approved", <c>DeviceId</c>/<c>Secret</c>/<c>RecoveryToken</c> are populated — the same credential a successful <c>/register</c> call would have returned, just delivered asynchronously once a human approves rather than synchronously against a pre-shared code.</summary>
public sealed record ActivationStatusResponse(string Status, Guid? DeviceId, string? Secret, string? RecoveryToken = null);

/// <summary>One row in the admin's pending-activations list — deliberately carries no secret, only what the admin needs to decide whether to approve.</summary>
public sealed record ActivationRequestSummary(Guid Id, string DisplayName, string Email, string KeyFingerprint, DateTimeOffset CreatedAtUtc);

// --- Forgotten password (2026-12-20) — see RelayDatabase's password_reset_requests remarks. The person asks from the PC login
// page (no credentials exist there), an admin sees the request, gives a one-time code by phone, the person types it in.
public sealed record PasswordResetRequestBody(string Email, string ProfileName, string? AppBuildSecret = null);
public sealed record PasswordResetRequestResponse(Guid RequestId);
public sealed record PasswordResetVerifyBody(Guid RequestId, string Code, string? AppBuildSecret = null);
public sealed record PasswordResetSummary(Guid Id, string Email, string ProfileName, DateTimeOffset CreatedAtUtc, bool CodeIssued, bool PushDelivered);
public sealed record PasswordResetCodeResponse(string Code, DateTimeOffset ExpiresAtUtc);

// --- Device management (2.1, 2026-09-17) — lets an admin see every registered device's staleness
// and pending-outbox depth, and deregister a dead one, instead of only discovering a ghost identity
// mid-incident (SSH + manual SQLite queries, see RelayDatabase.GetAllDevicesWithStatus's own remarks).

/// <summary>One registered device in the admin's device-management list. <c>DirectoryDisplayName</c>/<c>LastActiveAtUtc</c> are null if the device has never published to the directory (or its entry is old enough that <c>RelayDatabase.DirectoryActiveWindow</c> would already hide it from the member picker) — that's the actual "is this a ghost" signal, not <c>CreatedAtUtc</c>.</summary>
public sealed record RegisteredDeviceSummary(Guid Id, string DisplayName, DateTimeOffset CreatedAtUtc, string? DirectoryDisplayName, DateTimeOffset? LastActiveAtUtc, int PendingOutboxCount, string? Platform = null, Guid? ArimContactId = null, string? ArimContactName = null);

// --- Member directory (2026-09-06) — replaces manual contact-card generate/paste for starting a
// chat with someone already on this relay. Only makes sense BECAUSE activation above already had
// an admin approve every device's real identity; see RelayDatabase's own remarks on
// directory_entries for the trust-model note this relies on.

/// <summary>Upserts the CALLING (device-authenticated) device's own entry — carries no device id, since the relay already knows which device is asking from the X-Device-Id/X-Device-Secret headers, same auth as the /library/files endpoints. <c>HasSharedLibraryKey</c> (2026-10-12) is the same kind of device-self-reported status as <c>AppVersion</c>/<c>Platform</c> — see directory_entries.has_shared_library_key's own remarks.</summary>
public sealed record PublishDirectoryEntryRequest(string DisplayName, string PublicKeyBase64, string? AppVersion = null, string? FormalName = null, string? Platform = null, bool HasSharedLibraryKey = false);

/// <summary>See <c>RelayDatabase.SetDirectoryArimLink</c>'s own remarks.</summary>
public sealed record LinkArimContactRequest(Guid ArimContactId);

/// <summary>One other community member, resolvable straight into a chat session with no QR/paste step — <c>PublicKeyBase64</c> is the same chat-identity key a manually-shared contact card would have carried.</summary>
public sealed record DirectoryMemberSummary(Guid DeviceId, string DisplayName, string PublicKeyBase64, string? FormalName = null);

/// <summary>When a published identity last connected to the relay — INCLUDING ones the active-only member listing already hides, so a client can say "nepřipojen 3 dny" instead of just "missing".</summary>
public sealed record DirectoryLastSeen(string PublicKeyBase64, DateTimeOffset LastActiveAtUtc);

// --- Shared-library-key escrow (2026-09-11) — see the wrapped_library_keys table's own remarks. A
// device that HAS the key uploads it wrapped (ML-KEM to each recipient's public identity key) via
// the POST; a device that LACKS it fetches its own wrapped blob via the GET and unwraps locally.
// The relay only ever holds opaque ciphertext.

/// <summary>Uploads the shared library key wrapped for one specific recipient device. The caller (any key-holding, device-authenticated member) supplies the recipient's device id and the opaque wrapped blob.</summary>
public sealed record PublishWrappedKeyRequest(Guid RecipientDeviceId, string WrappedBlob);

/// <summary>The wrapped shared library key stored for the CALLING device, returned by GET /library/wrapped-key (404 if none has been escrowed for it yet).</summary>
public sealed record WrappedKeyResponse(string WrappedBlob);

// --- Shared diagnostics log (2026-09-10) — see IDiagnosticsReporter's own remarks for why this
// exists: a place any device can report a problem to, and any device (or an operator with SSH into
// the relay) can read from, so debugging a cross-device issue doesn't need physical access to every
// device involved. Device-authenticated (X-Device-Id/X-Device-Secret), same as /directory/*  and
// /library/files — not admin-gated, since any already-activated device is exactly who this should
// be visible to.

public sealed record ReportDiagnosticLogRequest(string Level, string Message, string? Context, string? ExceptionDetails);

/// <summary>
/// A batch of raw AppLog lines from one device (2026-09-26) — Kind is "errors" or "metrics".
/// <c>AppVersion</c> (2026-10-04, same "1.29 (32)" display+build shape as
/// <c>HttpContactDirectoryService.PublishSelfAsync</c>'s own field) is the version running RIGHT NOW,
/// at upload time — not necessarily the version active when every line in this batch was actually
/// logged (a device that was offline for a while can upload a backlog spanning an update it
/// installed in between). Good enough for the actual need (comparing when an error type was LAST
/// seen against what version introduced a fix for it): an upload batch straddling an update is rare
/// and self-corrects within one more upload cycle. Nullable so an older client that predates this
/// field is simply recorded with an unknown version, same tolerance as every other optional field
/// here.
/// </summary>
public sealed record AppLogUploadRequest(string Kind, List<string> Lines, string? AppVersion = null);

/// <summary><c>DeviceDisplayName</c> is resolved server-side against the CURRENT member directory, not stored at report time — see <c>RelayDatabase.GetRecentDiagnosticLogs</c>'s own remarks.</summary>
public sealed record DiagnosticLogEntryDto(Guid Id, string DeviceDisplayName, string Level, string Message, string? Context, string? ExceptionDetails, DateTimeOffset CreatedAtUtc);

// --- Logbook catalog sync (2026-09-10) — see ILogbookCatalogSyncService's own remarks. Same
// device-authenticated (X-Device-Id/X-Device-Secret), not-admin-gated shape as everything above.

public sealed record LogbookChecklistDto(Guid Id, string Name, IReadOnlyList<string> Items, DateTimeOffset CreatedAtUtc);

public sealed record LogbookProcedureTypeDto(Guid Id, string Name, string Abbreviation, string Category, DateTimeOffset CreatedAtUtc);

// --- Shared company phone/extension directory (2026-09-20) — see RelayDatabase's shared_contacts
// table and SharedContact's own remarks. Same device-authenticated, not-admin-gated shape as the
// Logbook catalog sync above.

public sealed record SharedContactDto(Guid Id, string DisplayName, string? Phone, string? Note, int SortOrder, DateTimeOffset CreatedAtUtc, string? Email = null);

/// <summary>One row of an admin-only bulk import (2026-09-29, "Telefonní seznam ARIM.xlsx" one-off) — server assigns Id/SortOrder/CreatedAtUtc, same as <see cref="SharedContactDto"/> minus the fields a fresh import never carries in from a spreadsheet.</summary>
public sealed record SharedContactImportRow(string DisplayName, string? Phone, string? Note);

/// <summary>One row of an admin-only bulk rename (2026-09-30, "- služební" relabeling of a couple of ARIM-imported entries) — only DisplayName changes, everything else about the row stays untouched.</summary>
public sealed record SharedContactRenameRow(Guid Id, string DisplayName);

public sealed record WorkplaceDto(Guid Id, string Name, string? Description, DateTimeOffset CreatedAtUtc);

/// <summary>Live sál status (2026-10-13) — see RelayDatabase's room_status table. NoteText (2026-10-14) is an optional admin/modifier-curated note (e.g. "sál pokračuje do služby") layered onto the status itself — null leaves whatever note is already stored untouched, so a caller that only changes the status doesn't have to resend it.</summary>
public sealed record SetRoomStatusRequest(Guid WorkplaceId, string WorkplaceName, string? StatusText, string? NoteText = null);

public sealed record RoomStatusDto(Guid WorkplaceId, string WorkplaceName, string StatusText, string UpdatedByDisplayName, DateTimeOffset UpdatedAtUtc, string NoteText);

/// <summary>Admin/Modifier-only full replace of the curated status-value list — see RelayDatabase's room_status_options table.</summary>
public sealed record SetRoomStatusOptionsRequest(List<string> Options);

/// <summary>Admin/Modifier-only full replace of the curated note list (2026-10-14) — see RelayDatabase's room_status_notes table.</summary>
public sealed record SetRoomStatusNoteOptionsRequest(List<string> Options);

/// <summary>Document download audit log (2026-09-30) — see RelayDatabase's document_downloads table. Posted device-authed on every "Stáhnout" tap; searched admin-secret-authed via GET /admin/document-downloads.</summary>
public sealed record DocumentDownloadLogRequest(string DisplayName, string DocumentTitle, Guid? SourceLibraryFileId);

public sealed record DocumentDownloadEntryDto(Guid Id, Guid DeviceId, string DisplayName, string DocumentTitle, Guid? SourceLibraryFileId, DateTimeOffset DownloadedAtUtc);

/// <summary>Body for both PUT and GET of an identity backup (2026-09-29) — see RelayDatabase's identity_backups table and IIdentityBackupService's own remarks. EnvelopeJson is opaque ciphertext to this relay; it's the client's own AES-256-GCM envelope, unrelated to anything this relay itself encrypts.</summary>
public sealed record IdentityBackupDto(string EnvelopeJson);

// --- Admin-assigned device policy + notice board (2026-09-24) — see RelayDatabase's device_policy
// and board_posts tables for the full reasoning. Roles and tab visibility used to be decided purely
// on-device (anyone could make themselves Admin), so an admin had no way to govern anyone else.

/// <summary>What the CALLING device is allowed to be. <c>Role</c> null means no admin has managed this device yet — the client then keeps its own local role rather than being demoted. <c>HiddenTabs</c> holds AppShell preference keys (e.g. <c>tab_chaty_visible</c>) the device must not show. <c>DocumentReviewer</c> (2026-10-01) is the separate Document Library review capability — see <c>device_policy</c>'s own remarks.</summary>
public sealed record DevicePolicyResponse(int? Role, IReadOnlyList<string> HiddenTabs, bool DocumentReviewer = false, bool PiccTeam = false);

/// <summary>One member as the admin's management screen sees them. <c>LastSeenUtc</c> is the directory's own last-published timestamp (null = never connected since the directory existed). <c>HasSharedLibraryKey</c> (2026-10-12) — see directory_entries.has_shared_library_key's own remarks. <c>ArimContactId</c>/<c>ArimContactName</c>/<c>ArimContactEmail</c> (2026-10-17) — same "Soukromé kontakty ARIM" link <c>RegisteredDeviceSummary</c> already carries, added here too so the admin's "Členové"/"Zařízení" screens can be merged and grouped by the same person.</summary>
public sealed record ManagedDeviceDto(Guid DeviceId, string DisplayName, int? Role, IReadOnlyList<string> HiddenTabs, DateTimeOffset? LastSeenUtc, bool DocumentReviewer = false, string? AppVersion = null, bool PiccTeam = false, bool HasSharedLibraryKey = false, Guid? ArimContactId = null, string? ArimContactName = null, string? ArimContactEmail = null);

/// <summary>Admin sets one member's role, which tabs they may not see, and (2026-10-01) whether they may review Document Library submissions, plus (2026-10-12) whether they're on the PICC team — see <c>device_policy</c>'s own remarks. A null <c>Role</c> clears the assignment and hands the role decision back to the device. A null <c>DocumentReviewer</c>/<c>PiccTeam</c> leaves that capability unchanged.</summary>
public sealed record SetDevicePolicyRequest(int? Role, IReadOnlyList<string>? HiddenTabs, bool? DocumentReviewer = null, bool? PiccTeam = null);

/// <summary>
/// PICC roster (2026-10-12) — see the picc_status/picc_roster_pointer tables' own remarks in
/// RelayDatabase for the split access model. <c>ContentBlob</c> in both is opaque to the relay,
/// same shared-library-key ciphertext convention as <see cref="CreateBoardPostRequest"/>.
/// </summary>
public sealed record SetPiccStatusRequest(string ContentBlob);
public sealed record PiccStatusResponse(string ContentBlob, DateTimeOffset UpdatedAtUtc);
public sealed record SetPiccRosterPointerRequest(Guid LibraryFileId);
public sealed record PiccRosterPointerResponse(Guid LibraryFileId, DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Opicentrum roster/volno board cache (2026-10-21) — same singleton-blob shape as
/// <see cref="SetPiccStatusRequest"/>/<see cref="PiccStatusResponse"/>; <c>ContentBlob</c> is opaque
/// JSON (plaintext, same trust level as room_status — not E2E ciphertext like board posts).
/// </summary>
// Shared by /opicentrum-roster-board and /opicentrum-volno-board (identical wire shape).
public sealed record SetOpicentrumBoardRequest(string ContentBlob);
public sealed record OpicentrumBoardResponse(string ContentBlob, DateTimeOffset UpdatedAtUtc);

// --- Document Library content-approval workflow (2026-10-01) — see the library_documents/
// library_document_versions/library_document_reviews tables' own remarks. Layered alongside the
// existing /library/files/* family; every version's actual encrypted content is an ordinary
// library_files row, uploaded via the exact same endpoint a private chat attachment already uses.

/// <summary>One reviewable Document Library entry, across however many versions it has had.</summary>
public sealed record LibraryDocumentDto(
    Guid Id, string Title, string FolderPath, string Status,
    Guid? CurrentVersionId, Guid? CurrentLibraryFileId,
    Guid CreatedByDeviceId, Guid? SubmittedByDeviceId, DateTimeOffset? SubmittedAtUtc,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);

/// <summary>The e-mail a device reports for its person — see <c>POST /me/email</c>.</summary>
public sealed record SetDeviceEmailRequest(string Email);

/// <summary>A document still being written or waiting for review, with its author's name — the Admin/Modifier overview "Rozpracované dokumenty" (2026-10-26).</summary>
public sealed record LibraryDocumentInProgressDto(LibraryDocumentDto Document, string AuthorName);

/// <summary>One content revision of a <see cref="LibraryDocumentDto"/>.</summary>
public sealed record LibraryDocumentVersionDto(Guid Id, Guid LibraryDocumentId, int VersionNumber, Guid LibraryFileId, Guid AuthorDeviceId, DateTimeOffset CreatedAtUtc, string? ChangeNote);

/// <summary>One reviewer decision — the content-lifecycle audit trail, the twin of <see cref="DocumentDownloadEntryDto"/>.</summary>
public sealed record LibraryDocumentReviewEntryDto(Guid Id, Guid LibraryDocumentId, Guid VersionId, Guid ReviewerDeviceId, string Decision, string? Comment, DateTimeOffset DecidedAtUtc);

/// <summary>Full detail (versions + review history) for the review-queue detail screen and the admin audit view.</summary>
public sealed record LibraryDocumentDetailDto(LibraryDocumentDto Document, IReadOnlyList<LibraryDocumentVersionDto> Versions, IReadOnlyList<LibraryDocumentReviewEntryDto> Reviews);

/// <summary>Creates a new Draft document from an already-uploaded (private, listed=false) library file.</summary>
/// <summary>Admin/Modifier assigns a CMS document to an editor. A null <c>DocumentId</c> allocates a new document id (a fresh assignment).</summary>
public sealed record AssignCmsEditorRequest(Guid? DocumentId, Guid EditorDeviceId, string Title, string FolderPath);

/// <summary><c>Audience</c> is private | selected | all; <c>RecipientDeviceIds</c> only matters for "selected" (each is resolved to that member's identity). <c>BodyBlob</c> is opaque to the relay.</summary>
public sealed record CreateCmsAnnotationRequest(Guid? Id, string Audience, List<Guid>? RecipientDeviceIds, string BodyBlob);

public sealed record CmsAnnotationReplyDto(Guid Id, Guid AuthorDeviceId, string AuthorName, string BodyBlob, DateTimeOffset CreatedAtUtc);

public sealed record CmsAnnotationDto(
    Guid Id, Guid DocumentId, Guid AuthorDeviceId, string AuthorName, string Audience, string BodyBlob, string Moderation,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, bool HiddenByMe, bool IsMine, List<CmsAnnotationReplyDto> Replies,
    bool CanModerate = false, string? IncorporatedInVersionId = null);

public sealed record AddCmsAnnotationReplyRequest(string BodyBlob);

/// <summary>Author's proposal of an annotation for incorporation (<c>Note</c> optional).</summary>
public sealed record ProposeCmsAnnotationRequest(string? Note);

/// <summary><c>Decision</c> is incorporated | declined | kept. <c>IncorporatedInVersionId</c> only matters for "incorporated" — the CMS document VersionId the moderator just saved.</summary>
public sealed record ModerateCmsAnnotationRequest(string Decision, string? Note, string? IncorporatedInVersionId = null);

/// <summary>One pending annotation in the shared moderation queue (<c>GET /cms/annotations/pending</c>, Admin/Modifier only).</summary>
public sealed record CmsPendingAnnotationDto(Guid Id, Guid DocumentId, string DocumentTitle, string AuthorName, string BodyBlob, DateTimeOffset CreatedAtUtc);

/// <summary>One of the caller's own annotations that has been proposed/decided (<c>GET /cms/my-annotations</c>).</summary>
public sealed record CmsMyAnnotationDto(Guid Id, string DocumentTitle, string Moderation, DateTimeOffset UpdatedAtUtc);

/// <summary>One assignable member: <c>DeviceId</c> is a device that represents them (all devices sharing the e-mail are covered by the grant).</summary>
public sealed record CmsMemberDto(Guid DeviceId, string DisplayName, string? Email);

public sealed record CmsEditorGrantDto(Guid DocumentId, Guid EditorDeviceId, string EditorDisplayName, string Title, string FolderPath, Guid GrantedBy, DateTimeOffset GrantedAtUtc, string? DocumentStatus);

public sealed record CreateLibraryDocumentRequest(string Title, string FolderPath, Guid LibraryFileId, string? ChangeNote, Guid? Id = null);

/// <summary>Stages a new version on an existing document from an already-uploaded private library file. Resets status to Draft.</summary>
public sealed record AddLibraryDocumentVersionRequest(Guid LibraryFileId, string? ChangeNote);

/// <summary>A reviewer's decision on a document's current pending version. <c>Comment</c> is required when <c>Decision</c> is "Rejected".</summary>
/// <summary><paramref name="FolderPath"/> (2026-11-18): where an approved document is filed in the library ("{Kategorie}" plus up to three "/{Podkategorie}" levels) — the reviewer places it there on approval. Null keeps its current folder (older apps).</summary>
public sealed record ReviewLibraryDocumentRequest(string Decision, string? Comment, string? FolderPath = null);

/// <summary>One library sub-category (2026-10-02) — see RelayDatabase's own schema remarks.</summary>
public sealed record LibrarySubcategoryDto(Guid Id, string ParentCategory, string Name, Guid CreatedByDeviceId, DateTimeOffset CreatedAtUtc);

/// <summary>POST /admin/activation-requests/{id}/approve (2026-11-18): the new member's role — 1 Modifier, 2 Viewer, 3 Redaktor; never 0 Admin.</summary>
public sealed record ApproveActivationRequestBody(int? Role);

/// <summary>POST /library/files/{id}/move (2026-11-18): the branch a teaching material moves to.</summary>
public sealed record MoveLibraryFileRequest(string FolderPath);

/// <summary><paramref name="OwnerDeviceId"/> (2026-11-18): only honoured on an admin-secret call — whose device the sub-category belongs to (may delete it in the app); a device call always owns what it creates.</summary>
public sealed record CreateLibrarySubcategoryRequest(string ParentCategory, string Name, Guid? OwnerDeviceId = null);

/// <summary>One external link filed under a sub-category.</summary>
public sealed record LibraryLinkDto(Guid Id, Guid SubcategoryId, string Title, string Url, Guid CreatedByDeviceId, DateTimeOffset CreatedAtUtc);

public sealed record CreateLibraryLinkRequest(Guid SubcategoryId, string Title, string Url);

/// <summary><c>ContentBlob</c> is opaque to the relay — the client encrypts the message with the shared community library key before posting, so the board is ciphertext at rest exactly like a library file.</summary>
public sealed record CreateBoardPostRequest(string ContentBlob);

/// <summary>One notice-board post. <c>AuthorDisplayName</c> is resolved against the live directory at read time, so a rename applies retroactively.</summary>
public sealed record BoardPostDto(Guid Id, Guid AuthorDeviceId, string AuthorDisplayName, string ContentBlob, DateTimeOffset CreatedAtUtc);

// --- Remote config / feature flags (2026-11-21) — see RelayDatabase's remote_config table remarks.
// GET /config is the whole key/value set (device-authenticated, same tier as /room-status/options);
// POST /admin/config sets or overwrites one key (X-Admin-Secret, same as every other /admin/* write).

/// <summary>Whole GET /config response — every flag/value an admin has set, untyped on the wire; the client decides how to parse each key it actually knows about.</summary>
public sealed record RemoteConfigResponse(IReadOnlyDictionary<string, string> Values);

// --- Unencrypted chat (2026-11-21) — see RelayDatabase's plain_chats tables' remarks. Device-authenticated; a chat is
// visible to every device of each member PERSON (devices sharing an e-mail), so these DTOs are already resolved for the caller.

/// <summary>One person the caller can start an unencrypted chat with — <c>DeviceId</c> is the device that represents them (all their devices share the chat). <c>PersonDeviceIds</c> (2026-11-28) lists ALL their devices, so the app can tell that an encrypted contact is the same person by device id instead of guessing from the name; older relays omit it.</summary>
public sealed record PlainChatPersonDto(Guid DeviceId, string DisplayName, IReadOnlyList<Guid>? PersonDeviceIds = null);

/// <summary>POST /plain-chats — one other person (and no title) opens/reuses a 1:1 chat; a title or several people makes a group. The caller is always a member.</summary>
public sealed record CreatePlainChatRequest(string? Title, List<Guid> MemberDeviceIds);

/// <summary><c>DisplayTitle</c> is resolved for the caller: the other person's name in a 1:1, the group title (or the member names) in a group. <c>OtherDeviceIds</c> (2026-11-28): every device of the other members' persons — for a 1:1 the app matches the encrypted session with the same person by device id; older relays omit it.</summary>
public sealed record PlainChatDto(Guid Id, string DisplayTitle, bool IsGroup, int MemberCount, string? LastMessageText, string? LastMessageSenderName, DateTimeOffset? LastMessageAtUtc, long LastSeq, bool LastMessageIsMine = false, IReadOnlyList<Guid>? OtherDeviceIds = null);

/// <summary><c>Seq</c> is the monotonic cursor for GET .../messages?after=; <c>IsMine</c> is true for a message sent from ANY of the caller's person's devices.</summary>
public sealed record PlainMessageDto(long Seq, Guid Id, Guid SenderDeviceId, string SenderName, string Body, DateTimeOffset CreatedAtUtc, bool IsMine,
    Guid? AttachmentId = null, string? AttachmentName = null, long? AttachmentSize = null);

/// <summary>One member of a plain chat as the caller sees it — <c>CanRemove</c> is true for someone else when the caller may manage this group (its founder's devices, or an Admin/Modifier).</summary>
public sealed record PlainChatMemberDto(Guid DeviceId, string DisplayName, bool IsMe, bool CanRemove, bool CanManage = false);

/// <summary>POST /plain-chats/{id}/members — <c>MemberDeviceId</c> is one of the devices returned by GET /plain-chats/{id}/addable.</summary>
public sealed record AddPlainChatMemberRequest(Guid MemberDeviceId);

public sealed record RenamePlainChatRequest(string? Title);

public sealed record ResetAccountRequest(string Email);

public sealed record ResetAccountResponse(int BackupsRemoved);

/// <summary>POST /admin/announcements — <c>Level</c> 0 info, 1 important, 2 critical; <c>ValidForDays</c> 0 = until deleted.</summary>
public sealed record CreateAnnouncementRequest(string Title, string Body, int Level = 0, int ValidForDays = 0);

/// <summary>What a device is shown (GET /announcements): it keeps coming back until the device acknowledges it.</summary>
public sealed record AnnouncementDto(Guid Id, string Title, string Body, int Level, DateTimeOffset CreatedAtUtc);

/// <summary>GET /announcements/all — the history a device can look back at; <c>Acknowledged</c> is this device's own confirmation.</summary>
public sealed record AnnouncementHistoryDto(Guid Id, string Title, string Body, int Level, DateTimeOffset CreatedAtUtc, bool Acknowledged);

// --- Oznámení archive (2026-11-29) — tabs/folders tree + notices; see RelayDatabase's notice_sections / notices remarks.
// Everyone reads; creating/changing/deleting is Admin/Modifier only. The notice text (title + body) is ciphertext (shared community key).

/// <summary>A tab (<c>ParentId</c> null) or a folder inside one; siblings are ordered by <c>SortOrder</c>.</summary>
public sealed record NoticeSectionDto(Guid Id, Guid? ParentId, string Name, int SortOrder);

/// <summary><c>Important</c> is the Admin/Modifier flag; <c>ExpiresAtUtc</c> says when it stops being current (it stays findable).</summary>
public sealed record NoticeDto(Guid Id, Guid? SectionId, string ContentBlob, bool Important, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, DateTimeOffset? ExpiresAtUtc, Guid AuthorDeviceId, string AuthorDisplayName);

/// <summary>GET /notices — the whole archive in one call (the tree is small; the client filters/searches locally).</summary>
public sealed record NoticesSnapshotDto(IReadOnlyList<NoticeSectionDto> Sections, IReadOnlyList<NoticeDto> Notices);

public sealed record CreateNoticeSectionRequest(Guid? ParentId, string Name);

public sealed record RenameNoticeSectionRequest(string Name);

/// <summary>POST /notices/sections/{id}/move — <c>ParentId</c> null moves it to the top level (a tab).</summary>
public sealed record MoveNoticeSectionRequest(Guid? ParentId);

/// <summary>POST/PUT /notices — <c>SectionId</c> null = "Nezařazené".</summary>
public sealed record SaveNoticeRequest(Guid? SectionId, string ContentBlob, bool Important = false, DateTimeOffset? ExpiresAtUtc = null);

/// <summary><c>Id</c> is an optional client-generated id that makes a retried send idempotent.</summary>
public sealed record SendPlainMessageRequest(string Body, Guid? Id = null);

/// <summary>POST /admin/config body — a null <c>Value</c> deletes the key (reverts every client to its own built-in default) instead of setting it to the literal string "null".</summary>
public sealed record SetRemoteConfigRequest(string Key, string? Value);
