using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SecureApp.Relay;

/// <summary>Metadata row for one file in the shared library — see <c>library_files</c>'s schema in <see cref="RelayDatabase.Initialize"/>.</summary>
public sealed record LibraryFileRecord(
    Guid Id,
    string FolderPath,
    string FileName,
    IReadOnlyList<string> Tags,
    long SizeBytes,
    Guid UploadedByDeviceId,
    DateTimeOffset UploadedAtUtc);

/// <summary>One library sub-category — see <c>library_subcategories</c>'s schema in <see cref="RelayDatabase.Initialize"/>.</summary>
public sealed record LibrarySubcategoryRecord(
    Guid Id,
    string ParentCategory,
    string Name,
    Guid CreatedByDeviceId,
    DateTimeOffset CreatedAtUtc);

/// <summary>One external link inside a sub-category — see <c>library_links</c>'s schema in <see cref="RelayDatabase.Initialize"/>.</summary>
public sealed record LibraryLinkRecord(
    Guid Id,
    Guid SubcategoryId,
    string Title,
    string Url,
    Guid CreatedByDeviceId,
    DateTimeOffset CreatedAtUtc);

public sealed record CmsAnnotationReplyRecord(Guid Id, Guid AuthorDeviceId, string AuthorName, string BodyBlob, DateTimeOffset CreatedAtUtc);

/// <summary>One annotation as a given viewer sees it (<c>IsMine</c>/<c>HiddenByMe</c> are relative to that viewer).</summary>
public sealed record CmsAnnotationRecord(
    Guid Id, Guid DocumentId, Guid AuthorDeviceId, string AuthorName, string Audience, string BodyBlob, string Moderation,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, bool HiddenByMe, bool IsMine, List<CmsAnnotationReplyRecord> Replies,
    bool CanModerate = false, string? IncorporatedInVersionId = null);

/// <summary>One pending annotation across all documents, for the shared "Poznámky ke schválení" queue (Admin/Modifier only).</summary>
public sealed record CmsPendingAnnotationRecord(
    Guid Id, Guid DocumentId, string DocumentTitle, string AuthorName, string BodyBlob, DateTimeOffset CreatedAtUtc);

/// <summary>One of the caller's own annotations that has been proposed/decided, for the author's own-device moderation-status poll.</summary>
public sealed record CmsMyAnnotationRecord(Guid Id, string DocumentTitle, string Moderation, DateTimeOffset UpdatedAtUtc);

/// <summary>One active per-document CMS editor grant; <c>DocumentStatus</c> is null until the first draft exists.</summary>
public sealed record CmsEditorGrantRecord(Guid DocumentId, Guid EditorDeviceId, string Title, string FolderPath, Guid GrantedBy, DateTimeOffset GrantedAtUtc, string? DocumentStatus);

/// <summary>One reviewable Document Library entry — see <c>library_documents</c>'s schema in <see cref="RelayDatabase.Initialize"/>.</summary>
public sealed record LibraryDocumentRecord(
    Guid Id, string Title, string FolderPath, string Status,
    Guid? CurrentVersionId, Guid? CurrentLibraryFileId,
    Guid CreatedByDeviceId, Guid? SubmittedByDeviceId, DateTimeOffset? SubmittedAtUtc,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);

/// <summary>One content revision of a <see cref="LibraryDocumentRecord"/> — see <c>library_document_versions</c>'s schema.</summary>
public sealed record LibraryDocumentVersionRecord(Guid Id, Guid LibraryDocumentId, int VersionNumber, Guid LibraryFileId, Guid AuthorDeviceId, DateTimeOffset CreatedAtUtc, string? ChangeNote);

/// <summary>One reviewer decision — see <c>library_document_reviews</c>'s schema.</summary>
public sealed record LibraryDocumentReviewRecord(Guid Id, Guid LibraryDocumentId, Guid VersionId, Guid ReviewerDeviceId, string Decision, string? Comment, DateTimeOffset DecidedAtUtc);

/// <summary>One pending/decided activation request — see <c>Contracts.cs</c>'s own remarks for the flow this replaces.</summary>
public sealed record ActivationRequestRecord(
    Guid Id,
    string DisplayName,
    string Email,
    string KeyFingerprint,
    string Status,
    DateTimeOffset CreatedAtUtc,
    Guid? AssignedDeviceId);

/// <summary>One unencrypted chat (2026-11-21) — see the plain_chats table's schema remarks in <see cref="RelayDatabase.Initialize"/>. <c>MemberDeviceIds</c> are the devices the chat was addressed to; every sibling device of each is a member too.</summary>
public sealed record PersonInviteRecord(string DisplayName, string Email, DateTimeOffset ExpiresAtUtc);

public sealed record RemovedMemberRecord(long Id, string DisplayName, string? Email, int? Role, DateTimeOffset RemovedAtUtc);

/// <summary>An admin announcement (2026-11-28) shown to every device until it acknowledges it. Level: 0 info, 1 important, 2 critical.</summary>
public sealed record AnnouncementRecord(Guid Id, string Title, string Body, int Level, DateTimeOffset CreatedAtUtc, DateTimeOffset? ExpiresAtUtc);

/// <summary>An announcement as the admin sees it: how many devices acknowledged it out of how many exist.</summary>
public sealed record AdminAnnouncementRecord(Guid Id, string Title, string Body, int Level, DateTimeOffset CreatedAtUtc, DateTimeOffset? ExpiresAtUtc, int AckCount, int DeviceCount);

/// <summary>A tab (no parent) or folder (has a parent) of the Oznámení archive (2026-11-29). Siblings are ordered by <c>SortOrder</c>.</summary>
public sealed record NoticeSectionRecord(Guid Id, Guid? ParentId, string Name, int SortOrder);

/// <summary>One notice of the archive. <c>ContentBlob</c> is opaque ciphertext (title + text, encrypted client-side with the shared community key); <c>Important</c> is the Admin/Modifier flag, <c>ExpiresAtUtc</c> marks it as no longer current (it stays findable).</summary>
public sealed record NoticeRecord(Guid Id, Guid? SectionId, string ContentBlob, bool Important, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, DateTimeOffset? ExpiresAtUtc, Guid AuthorDeviceId, string AuthorDisplayName);

public sealed record OpenPersonInviteRecord(string Id, string DisplayName, string Email, int Role, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc);
public sealed record PlainChatRecord(Guid Id, string? Title, bool IsGroup, DateTimeOffset CreatedAtUtc, IReadOnlyList<Guid> MemberDeviceIds, Guid CreatedByDeviceId);

public sealed record PlainMessageRecord(long Seq, Guid Id, Guid ChatId, Guid SenderDeviceId, string Body, DateTimeOffset CreatedAtUtc,
    Guid? AttachmentId = null, string? AttachmentName = null, long? AttachmentSize = null);

/// <summary>One registered device for the admin's device-management list (2.1, 2026-09-17) — see <see cref="RelayDatabase.GetAllDevicesWithStatus"/>'s own remarks.</summary>
public sealed record RegisteredDeviceRecord(
    Guid Id,
    string DisplayName,
    DateTimeOffset CreatedAtUtc,
    string? DirectoryDisplayName,
    DateTimeOffset? LastActiveAtUtc,
    int PendingOutboxCount,
    string? Platform = null,
    Guid? ArimContactId = null,
    string? ArimContactName = null);

/// <summary>
/// Plain SQLite storage (not SQLCipher) for the relay's own bookkeeping — devices, invites, and
/// the store-and-forward outbox. Deliberate simplicity/security tradeoff, stated explicitly: the
/// relay never sees plaintext chat content (outbox rows hold already-ratchet-encrypted
/// <c>MessageEnvelope</c> JSON), so the only genuinely sensitive data here is device secrets —
/// and those are salted + HMAC-hashed, never stored raw.
/// </summary>
public sealed partial class RelayDatabase
{
    private readonly string _connectionString;

    /// <summary>Where shared-library ciphertext blobs live on disk — metadata is in SQLite (<c>library_files</c>), content is not, so a large file never bloats the SQLite file/WAL.</summary>
    public string LibraryFilesDirectory { get; }

    /// <summary>Where a deregistered device's own logs are kept (2026-11-18) — next to the database, never served.</summary>
    private readonly string _archiveDirectory;

    public RelayDatabase(IConfiguration configuration)
    {
        var dbPath = configuration["SECUREAPP_RELAY_DB_PATH"] ?? Path.Combine(AppContext.BaseDirectory, "relay.db3");
        _connectionString = $"Data Source={dbPath}";
        _archiveDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dbPath)) ?? AppContext.BaseDirectory, "archive", "deregistered");

        LibraryFilesDirectory = configuration["SECUREAPP_RELAY_LIBRARY_DIR"] ?? Path.Combine(AppContext.BaseDirectory, "library-files");
        Directory.CreateDirectory(LibraryFilesDirectory);

        // Plain-chat attachments sit next to the library blobs (same mounted volume in production).
        PlainAttachmentsDirectory = configuration["SECUREAPP_RELAY_PLAIN_ATTACHMENTS_DIR"]
            ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(LibraryFilesDirectory)) ?? AppContext.BaseDirectory, "plain-attachments");
        Directory.CreateDirectory(PlainAttachmentsDirectory);
    }

    /// <summary>Where the files attached to unencrypted-chat messages live on disk (2026-11-23) — deliberately readable by the relay, like the chat text itself.</summary>
    public string PlainAttachmentsDirectory { get; }

    public string GetPlainAttachmentPath(Guid attachmentId) => Path.Combine(PlainAttachmentsDirectory, attachmentId.ToString("N") + ".bin");

    public string GetLibraryFilePath(Guid id) => Path.Combine(LibraryFilesDirectory, id.ToString("N") + ".bin");

    public void Initialize()
    {
        using var connection = OpenConnection();
        InitializeDuty(connection);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS devices (
                id                TEXT PRIMARY KEY NOT NULL,
                secret_salt       BLOB NOT NULL,
                secret_hash       BLOB NOT NULL,
                display_name      TEXT NOT NULL,
                created_at_utc    TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS invites (
                code                TEXT PRIMARY KEY NOT NULL,
                display_name_hint   TEXT NULL,
                expires_at_utc      TEXT NOT NULL,
                consumed_at_utc     TEXT NULL
            )
            """);
        // 2026-10-05, user's own ask: a WireGuard peer created for a new member's onboarding (see
        // /admin/wireguard/clients) is real network access the instant it's created — if the person
        // never actually finishes installing/registering the app, that access sits open indefinitely
        // with nothing else tracking it (wg-easy itself has no concept of "unused"). Tracked here so
        // WireGuardOnboardingSweepService can delete it from wg-easy if no new device shows up within
        // an hour — see that class's own remarks for the full matching logic.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS pending_wireguard_peers (
                wg_client_id      TEXT PRIMARY KEY NOT NULL,
                name              TEXT NOT NULL,
                created_at_utc    TEXT NOT NULL
            )
            """);

        // WireGuard pickup codes (2026-10-07, user's own ask: a non-admin colleague should be able
        // to self-onboard a brand-new PC with ONLY new-pc-onboarding.bat and a short code — never the
        // admin secret, never a .conf file handed over separately). Same one-time-use shape as
        // `invites` above (code/expires/consumed), deliberately a SEPARATE table rather than reusing
        // `invites` itself — that one is specifically for SecureApp's own device-activation flow
        // (/register reads it), and conflating two different "what does this code unlock" semantics
        // in one table risks a future bug more than a few duplicate columns costs. config_text is the
        // already-created WireGuard client's real .conf content (admin already paid wg-easy's own
        // "create a client" cost via /admin/wireguard/clients; this table just lets ONE later
        // unauthenticated GET hand that same content back exactly once).
        // Vestavěný tunel (2026-10-31, VPN_EMBED_PLAN.md) — appka si teď o svůj WireGuard peer žádá
        // sama (POST /device/wireguard/config, authentizovaně vlastním device tokenem), ne člověk
        // přes pickup kód. Tahle tabulka páruje device_id s wg-easy peerem napořád, aby appka při
        // druhém a dalším zavolání dostala AKTUÁLNÍ config téhož peera (ne nový pokaždé) — admin tak
        // může parametry (AllowedIPs/keepalive) měnit centrálně a appka si je sama vyzvedne.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS device_wireguard_peers (
                device_id         TEXT PRIMARY KEY NOT NULL,
                wg_client_id      TEXT NOT NULL,
                created_at_utc    TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS wireguard_pickup_codes (
                code              TEXT PRIMARY KEY NOT NULL,
                config_text       TEXT NOT NULL,
                member_name       TEXT NOT NULL,
                created_at_utc    TEXT NOT NULL,
                expires_at_utc    TEXT NOT NULL,
                consumed_at_utc   TEXT NULL
            )
            """);
        // Pending member roles (2026-10-14, user's own ask, after discovering that no device anywhere
        // had ever had a device_policy row set: "pri vytvareni noveho uzivatele bude admin zadavat
        // roli ta se ulozi na relay" — the admin should pick a new member's role at the same moment
        // they create their WireGuard access (/admin/wireguard/clients below), not have to remember
        // to go set it separately in "Správa členů" after the fact. But the actual device row doesn't
        // exist yet at that point — it's only created later, asynchronously, when the new member's
        // own phone/PC calls /activation/request (auto-approved, no admin step there) — so the
        // intended role is parked here, keyed by the same member name the admin already typed, and
        // applied the moment that device is actually created (see ApproveActivationRequest's caller
        // in Program.cs). name_normalized avoids a case/whitespace mismatch between what the admin
        // typed and what the new member's own device later reports as its display name. One-time use
        // (consumed, not just read) and time-boxed the same way wireguard_pickup_codes is, so a stale
        // entry can never silently apply to an unrelated later registration reusing the same name.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS pending_member_roles (
                name_normalized   TEXT PRIMARY KEY NOT NULL,
                role              INTEGER NOT NULL,
                created_at_utc    TEXT NOT NULL
            )
            """);

        Execute(connection, """
            CREATE TABLE IF NOT EXISTS outbox (
                id                    TEXT PRIMARY KEY NOT NULL,
                recipient_device_id   TEXT NOT NULL,
                frame_json            TEXT NOT NULL,
                created_at_utc        TEXT NOT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_outbox_recipient ON outbox(recipient_device_id)");

        Execute(connection, """
            CREATE TABLE IF NOT EXISTS library_files (
                id                       TEXT PRIMARY KEY NOT NULL,
                folder_path              TEXT NOT NULL,
                file_name                TEXT NOT NULL,
                tags_json                TEXT NOT NULL,
                size_bytes               INTEGER NOT NULL,
                content_hash             TEXT NOT NULL,
                uploaded_by_device_id    TEXT NOT NULL,
                uploaded_at_utc          TEXT NOT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_library_files_folder ON library_files(folder_path)");

        // Library sub-categories (2026-10-02) — an explicit, admin/modifier-managed registry, unlike
        // the top-level categories (still just distinct library_files.folder_path values, discovered
        // from real uploads). A sub-category needs to exist and be visible BEFORE any file is in it
        // (so there is something to tap/upload into), which plain folder-path discovery can't give —
        // nothing to discover from an empty folder. parent_category is one of the fixed top-level
        // names the client already knows (not a foreign key — those aren't stored anywhere server-side,
        // same as the top-level categories themselves).
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS library_subcategories (
                id                       TEXT PRIMARY KEY NOT NULL,
                parent_category          TEXT NOT NULL,
                name                     TEXT NOT NULL,
                created_by_device_id     TEXT NOT NULL,
                created_at_utc           TEXT NOT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_library_subcategories_parent ON library_subcategories(parent_category)");

        // Library links (2026-10-02) — a sub-category's content is files (library_files, via the
        // existing upload endpoint, FolderPath set to "{ParentCategory}/{SubcategoryName}") PLUS
        // optionally plain external links (PubMed, ČSARIM, etc.) — no ciphertext, no upload, just an
        // opaque title+URL pair scoped to one sub-category.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS library_links (
                id                       TEXT PRIMARY KEY NOT NULL,
                subcategory_id           TEXT NOT NULL,
                title                    TEXT NOT NULL,
                url                      TEXT NOT NULL,
                created_by_device_id     TEXT NOT NULL,
                created_at_utc           TEXT NOT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_library_links_subcategory ON library_links(subcategory_id)");
        // 2026-09-14: is_listed distinguishes a real community-library file (1) from a PRIVATE chat
        // attachment (0) — same encrypted storage, but private ones are hidden from the library browser
        // and reachable only by the id carried in the E2EE chat message. Guarded ALTER (SQLite has no
        // ADD COLUMN IF NOT EXISTS); existing rows default to listed.
        if (!ColumnExists(connection, "library_files", "is_listed"))
            Execute(connection, "ALTER TABLE library_files ADD COLUMN is_listed INTEGER NOT NULL DEFAULT 1");

        // 2026-11-18: library files taken out of the library (deleted, or a teaching document withdrawn) — devices drop
        // their local copies of exactly these, so Dokumenty keeps mirroring the relay. A private chat attachment is
        // never listed here, so its local copy is never touched.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS library_removed_files (
                id                       TEXT PRIMARY KEY NOT NULL,
                removed_at_utc           TEXT NOT NULL
            )
            """);

        // device_secret holds the new device's PLAINTEXT bearer secret once approved — unlike
        // `devices.secret_hash` (salted + HMAC-hashed, never recoverable), this one genuinely needs
        // to be readable back out, since it's the only channel that ever hands the secret to the
        // still-unregistered device (see GetActivationRequestSecret's remarks). Equivalent exposure
        // to what /register already does today (returns a plaintext secret over an unauthenticated
        // call, gated only by possessing a valid one-time invite code) — here the request's own
        // unguessable GUID plays that same role instead of a typed-in code.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS activation_requests (
                id                    TEXT PRIMARY KEY NOT NULL,
                display_name          TEXT NOT NULL,
                email                 TEXT NOT NULL,
                key_fingerprint       TEXT NOT NULL,
                status                TEXT NOT NULL,
                created_at_utc        TEXT NOT NULL,
                decided_at_utc        TEXT NULL,
                assigned_device_id    TEXT NULL,
                device_secret         TEXT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_activation_requests_status ON activation_requests(status)");

        // Member directory (2026-09-06) — one row per device that has opted in by calling
        // /directory/publish (every device does this automatically on connect once the client-side
        // feature ships; an old device that never reconnects since just never appears here, rather
        // than needing a data migration). Trust-model note, stated explicitly because it's a real
        // shift: this only makes sense because every device already went through admin-approved
        // activation above — the relay is deliberately treating "this device is registered" as
        // "safe to hand its public key to any other registered device", not just "safe to route
        // ciphertext to" like the plain `devices` table already implied. A small, admin-curated
        // community's reasonable tradeoff, not a universal one.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS directory_entries (
                device_id         TEXT PRIMARY KEY NOT NULL,
                display_name      TEXT NOT NULL,
                public_key        BLOB NOT NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);

        // Admin-assigned per-device policy (2026-09-24). Until now a device's Role was chosen by
        // whoever held the device — ICurrentUserService defaults to Admin and Settings let anyone
        // switch freely — so "admin" meant nothing across the community. Tab visibility had the same
        // shape: a per-device Preferences toggle each user set for themselves only. Both now have a
        // single source of truth here, which a device fetches for ITSELF on connect (GET /me/policy)
        // and an admin sets for anyone (POST /admin/users/{id}/policy).
        //
        // A device with NO row here keeps whatever it decides locally — deliberately NOT a silent
        // demotion to Viewer, which would lock every already-running install (including the admin's
        // own phone) out of its admin UI the moment this deploys. The admin opts each member in by
        // assigning them once; absence means "not managed yet", not "untrusted".
        //
        // hidden_tabs is a JSON array of AppShell's own preference keys (tab_chaty_visible etc.), so
        // the client needs no key mapping and a tab added later needs no schema change here.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS device_policy (
                device_id         TEXT PRIMARY KEY NOT NULL,
                role              INTEGER NULL,
                hidden_tabs       TEXT NOT NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);
        // device_emails (2026-10-26, user: "sloučit pod jeden mail všechna zařízení, na kterých se zaregistroval pod
        // stejným mailem") — the e-mail a device reports for its person (typed at registration / in Účet). One person =
        // one e-mail, any number of devices; see GetSiblingDevices for how that links devices and what is shared.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS device_emails (
                device_id         TEXT PRIMARY KEY NOT NULL,
                email             TEXT NOT NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);
        // document_reviewer (2026-10-01) — a separate, orthogonal capability for the Document Library
        // content-approval workflow, deliberately NOT folded into `role`: the user scoped review
        // capability to documents only, and a device can be Modifier-and-Reviewer at once. Same
        // guarded-ALTER pattern as library_files.is_listed (SQLite has no ADD COLUMN IF NOT EXISTS).
        if (!ColumnExists(connection, "device_policy", "document_reviewer"))
            Execute(connection, "ALTER TABLE device_policy ADD COLUMN document_reviewer INTEGER NOT NULL DEFAULT 0");

        // picc_team (2026-10-12, user's own ask: "admin urci uzivatele, ktery bude videt i sestry picc
        // teamu") — same orthogonal-capability shape as document_reviewer right above: not a Role value,
        // a device can be Modifier-and-PiccTeam at once. Gates both who may upload the PICC roster
        // (picc_roster_pointer below) and who may see the nurses names it contains — the current
        // on-call DOCTOR'S name is NOT gated by this (see picc_status below), only the nurses are.
        if (!ColumnExists(connection, "device_policy", "picc_team"))
            Execute(connection, "ALTER TABLE device_policy ADD COLUMN picc_team INTEGER NOT NULL DEFAULT 0");

        // app_version (2026-10-01) — reported by the client on every /directory/publish call (already
        // fired on nearly every app launch, see HttpContactDirectoryService.PublishSelfAsync's own
        // remarks), so the admin's member screen can see at a glance who is on an outdated build
        // without having to ask each member to read it off their own Settings screen. Nullable: an
        // older client that predates this field simply never sends it, same tolerance as every other
        // guarded-ALTER column in this file.
        if (!ColumnExists(connection, "directory_entries", "app_version"))
            Execute(connection, "ALTER TABLE directory_entries ADD COLUMN app_version TEXT NULL");

        // formal_name (2026-10-08) — Jméno+Příjmení, published alongside display_name (the nick-or-
        // fallback string) so a peer's chat-list row can reveal it on long-press without touching the
        // QR/contact-card handshake, which is already at capacity (see QrBlobCodec's own remarks).
        // Null for a device that hasn't set Jméno/Příjmení yet (pre-2026-10-08 profile).
        if (!ColumnExists(connection, "directory_entries", "formal_name"))
            Execute(connection, "ALTER TABLE directory_entries ADD COLUMN formal_name TEXT NULL");

        // platform + arim_contact_id (2026-10-08, user's own ask: "je treba aby bylo jasno jaky
        // uzivatel apku pouziva... uz je na mobilu neni na pc ci iphone" — an admin overview of which
        // PLATFORMS a known person already has the app on). platform is the OS-reported
        // DeviceInfo.Current.Platform string (Android/iOS/WinUI/MacCatalyst); arim_contact_id links
        // this device to the "Soukromé kontakty ARIM" row it successfully reconciled against
        // (SettingsViewModel's Save flow), so the admin device list can GROUP devices by person
        // instead of listing them as unrelated rows. Both null until a device running this build (or
        // later) actually publishes/reconciles.
        if (!ColumnExists(connection, "directory_entries", "platform"))
            Execute(connection, "ALTER TABLE directory_entries ADD COLUMN platform TEXT NULL");
        if (!ColumnExists(connection, "directory_entries", "arim_contact_id"))
            Execute(connection, "ALTER TABLE directory_entries ADD COLUMN arim_contact_id TEXT NULL");

        // has_shared_library_key (2026-10-12, user's own ask after a real report of bogus Nástěnka
        // notifications — see HttpCommunityBoardService's own remarks: this device self-reports
        // whether it currently holds the shared library key, same self-reported shape as app_version/
        // platform above, piggybacked on the same /directory/publish call — the relay has no other
        // way to know a device's local vault state. Admin's "Správa členů" screen surfaces it so a
        // member stuck without the key is visible there instead of only discoverable by them
        // reporting broken Nástěnka/library content. Defaults to 0 (false) for an older client that
        // predates this field.
        if (!ColumnExists(connection, "directory_entries", "has_shared_library_key"))
            Execute(connection, "ALTER TABLE directory_entries ADD COLUMN has_shared_library_key INTEGER NOT NULL DEFAULT 0");

        // Document Library content-approval workflow (2026-10-01) — layered ALONGSIDE library_files,
        // never migrating it: an existing library_files row with no matching row here simply has no
        // review history, still found the normal way via GET /library/files. Each version's actual
        // encrypted content IS an ordinary library_files row (library_file_id below) — staging a
        // version reuses the existing upload endpoint verbatim, same call a private chat attachment
        // already uses (listed=false), so no new crypto/storage code exists anywhere in this feature.
        // Status: Draft -> PendingReview -> Published | Rejected (Rejected loops back to Draft via a
        // new version + resubmit). Approve IS publish — one step, matching TryPublishLibraryFile's own
        // single-step shape rather than adding a separate release step nothing else here has.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS library_documents (
                id                        TEXT PRIMARY KEY NOT NULL,
                title                     TEXT NOT NULL,
                folder_path               TEXT NOT NULL,
                status                    TEXT NOT NULL,
                current_version_id        TEXT NULL,
                current_library_file_id   TEXT NULL,
                created_by_device_id      TEXT NOT NULL,
                submitted_by_device_id    TEXT NULL,
                submitted_at_utc          TEXT NULL,
                created_at_utc            TEXT NOT NULL,
                updated_at_utc            TEXT NOT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_library_documents_status ON library_documents(status)");

        Execute(connection, """
            CREATE TABLE IF NOT EXISTS library_document_versions (
                id                      TEXT PRIMARY KEY NOT NULL,
                library_document_id     TEXT NOT NULL,
                version_number          INTEGER NOT NULL,
                library_file_id         TEXT NOT NULL,
                author_device_id        TEXT NOT NULL,
                created_at_utc          TEXT NOT NULL,
                change_note             TEXT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_library_document_versions_doc ON library_document_versions(library_document_id)");

        // Append-only — the direct audit-trail twin of document_downloads, but for approval decisions
        // rather than downloads. Admin-only search via GET /admin/library-documents/audit.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS library_document_reviews (
                id                      TEXT PRIMARY KEY NOT NULL,
                library_document_id     TEXT NOT NULL,
                version_id              TEXT NOT NULL,
                reviewer_device_id      TEXT NOT NULL,
                decision                TEXT NOT NULL,
                comment                 TEXT NULL,
                decided_at_utc          TEXT NOT NULL
            )
            """);

        // CMS per-document editor grants (CMS_PLAN.md, phase 2c). Active grant = ended_at_utc IS NULL; it
        // ends automatically when the document is approved (ApproveLibraryDocumentVersion) or when an
        // Admin/Modifier revokes it. title is the assignment's working title until the first draft exists.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS cms_document_editors (
                document_id       TEXT NOT NULL,
                editor_device_id  TEXT NOT NULL,
                title             TEXT NOT NULL,
                folder_path       TEXT NOT NULL,
                granted_by        TEXT NOT NULL,
                granted_at_utc    TEXT NOT NULL,
                ended_at_utc      TEXT NULL,
                end_reason        TEXT NULL
            )
            """);
        // CMS annotations (CMS_PLAN.md, phase 4). body_blob is opaque to the relay (anchor + text, encrypted
        // with the shared community key like board posts; per-recipient envelopes are phase 6). The relay
        // does enforce VISIBILITY: audience 'private' = author only, 'selected' = author + the recipients,
        // 'all' = every member; Admin sees everything. A member is identified by e-mail (see
        // cms_document_editors), falling back to "dev:<deviceId>". annotation_hides is the per-member
        // "ignore" — deliberately a separate record, never a field on the annotation.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS cms_annotations (
                id                TEXT PRIMARY KEY NOT NULL,
                document_id       TEXT NOT NULL,
                author_device_id  TEXT NOT NULL,
                author_key        TEXT NOT NULL,
                audience          TEXT NOT NULL,
                body_blob         TEXT NOT NULL,
                moderation        TEXT NOT NULL DEFAULT 'none',
                created_at_utc    TEXT NOT NULL,
                updated_at_utc    TEXT NOT NULL,
                deleted_at_utc    TEXT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_cms_annotations_doc ON cms_annotations(document_id)");
        // Phase 5: set only when moderation='incorporated' — the CMS document VersionId the moderator
        // saved after manually working the annotation's text into a block (CmsEditorPage's "pending
        // annotation" banner). Purely informational; it does not gate anything.
        if (!ColumnExists(connection, "cms_annotations", "incorporated_in_version_id"))
            Execute(connection, "ALTER TABLE cms_annotations ADD COLUMN incorporated_in_version_id TEXT NULL");
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_cms_annotations_moderation ON cms_annotations(moderation)");
        Execute(connection, "CREATE TABLE IF NOT EXISTS cms_annotation_recipients (annotation_id TEXT NOT NULL, member_key TEXT NOT NULL, PRIMARY KEY (annotation_id, member_key))");
        Execute(connection, "CREATE TABLE IF NOT EXISTS cms_annotation_hides (annotation_id TEXT NOT NULL, member_key TEXT NOT NULL, hidden_at_utc TEXT NOT NULL, PRIMARY KEY (annotation_id, member_key))");
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS cms_annotation_replies (
                id                TEXT PRIMARY KEY NOT NULL,
                annotation_id     TEXT NOT NULL,
                author_device_id  TEXT NOT NULL,
                body_blob         TEXT NOT NULL,
                created_at_utc    TEXT NOT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_cms_annotation_replies_ann ON cms_annotation_replies(annotation_id)");

        // Moderation (phase 5): append-only audit of proposals and decisions, the annotation twin of
        // library_document_reviews. moderation on cms_annotations is the current state
        // (none | pending | incorporated | declined | kept).
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS cms_annotation_events (
                id              TEXT PRIMARY KEY NOT NULL,
                annotation_id   TEXT NOT NULL,
                actor_device_id TEXT NOT NULL,
                action          TEXT NOT NULL,
                note            TEXT NULL,
                at_utc          TEXT NOT NULL
            )
            """);

        // The grant belongs to the MEMBER, identified by e-mail (user's decision 2026-10-18: a member has
        // several devices but one e-mail). editor_device_id stays as the device it was assigned through
        // and as the fallback identity when no e-mail is known for that device.
        if (!ColumnExists(connection, "cms_document_editors", "editor_email"))
            Execute(connection, "ALTER TABLE cms_document_editors ADD COLUMN editor_email TEXT NULL");
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_cms_document_editors_doc ON cms_document_editors(document_id)");
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_cms_document_editors_editor ON cms_document_editors(editor_device_id)");

        // Notice board (2026-09-24) — Admin/Modifier post a message that every member sees on the
        // Nastenka tab. content_blob is OPAQUE to the relay: the client encrypts it with the shared
        // community library key (which every member already holds via the wrapped-key escrow above),
        // so the board gets the same "relay stores ciphertext it cannot read" treatment as library
        // files, rather than becoming the one plaintext channel in an otherwise encrypted app.
        //
        // The author's display name is deliberately NOT stored here — it is resolved against the
        // CURRENT directory at read time, same as GetRecentDiagnosticLogs already does, so a rename
        // applies retroactively instead of freezing whatever the name was when posting.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS board_posts (
                id                 TEXT PRIMARY KEY NOT NULL,
                author_device_id   TEXT NOT NULL,
                content_blob       TEXT NOT NULL,
                created_at_utc     TEXT NOT NULL
            )
            """);

        // PICC roster (2026-10-12) — two singleton rows (fixed id="current"), deliberately split in
        // two so the relay itself can enforce who sees what, not just the client UI:
        //   - picc_status: just today's on-call PICC DOCTOR's name, ciphertext (same shared-library-key
        //     AES-GCM scheme board_posts.content_blob uses) — reading this is open to ANY device
        //     (see /picc/status below), same trust level as the board.
        //   - picc_roster_pointer: which shared-library file (picc_team's own manual xlsx upload,
        //     uploaded is_listed=0 so it never shows in the ordinary library browser) holds the FULL
        //     roster, doctors AND nurses. Reading the pointer is gated to picc_team/Admin devices (see
        //     /picc/roster-pointer below) — a device that can't read the pointer can never learn that
        //     file's id, so it can never download the nurses' names either.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS picc_status (
                id                 TEXT PRIMARY KEY NOT NULL,
                content_blob       TEXT NOT NULL,
                updated_by_device  TEXT NOT NULL,
                updated_at_utc     TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS picc_roster_pointer (
                id                 TEXT PRIMARY KEY NOT NULL,
                library_file_id    TEXT NOT NULL,
                updated_by_device  TEXT NOT NULL,
                updated_at_utc     TEXT NOT NULL
            )
            """);

        // Opicentrum roster/volno board cache (2026-10-21) — same singleton-row shape as picc_status
        // above, one row each (fixed id="current"). Unlike picc_status, BOTH read and write are
        // Admin/Modifier-gated (see /opicentrum-roster-board and /opicentrum-volno-board in Program.cs)
        // — the user's own explicit scope decision was "Admin + Modifier" access to this board, not
        // open read like the PICC doctor name or the notice board. content_blob is plaintext JSON
        // (a roster/leave snapshot, same trust level as room_status), not ciphertext.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS opicentrum_roster_board (
                id                 TEXT PRIMARY KEY NOT NULL,
                content_blob       TEXT NOT NULL,
                updated_by_device  TEXT NOT NULL,
                updated_at_utc     TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS opicentrum_volno_board (
                id                 TEXT PRIMARY KEY NOT NULL,
                content_blob       TEXT NOT NULL,
                updated_by_device  TEXT NOT NULL,
                updated_at_utc     TEXT NOT NULL
            )
            """);
        // Staffing config for the position suggestions (2026-10-25, POZICE_NAVRH_PLAN.md): doctors' grades,
        // target shares, workplace rules, duty-slot mapping. Same singleton-row shape; read Admin/Modifier,
        // write Admin only (Program.cs).
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS opicentrum_staffing_config (
                id                 TEXT PRIMARY KEY NOT NULL,
                content_blob       TEXT NOT NULL,
                updated_by_device  TEXT NOT NULL,
                updated_at_utc     TEXT NOT NULL
            )
            """);

        // Shared-library-key escrow (2026-09-11) — the robust, fully-automatic way a device gets the
        // community's shared library key with zero user action, replacing the fragile peer-to-peer-
        // over-the-chat-ratchet delivery that kept failing on broken sessions / both-devices-online
        // timing. A device that HAS the key wraps it (ML-KEM encapsulation to each other member's
        // published directory public key + AES-GCM) and stores the per-recipient ciphertext here; a
        // device that LACKS it fetches its own wrapped blob whenever it comes online and unwraps with
        // its own private identity key. The relay only ever holds ML-KEM ciphertext it cannot read —
        // same trust boundary as library_files (ciphertext-only) — so escrowing here does NOT let the
        // relay decrypt the library. One row per recipient device; any key-holder may (re)write it.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS wrapped_library_keys (
                recipient_device_id TEXT PRIMARY KEY NOT NULL,
                wrapped_blob        TEXT NOT NULL,
                updated_at_utc      TEXT NOT NULL
            )
            """);

        // Shared diagnostics log (2026-09-10) — the user's own ask, straight after finishing the
        // S23+ WireGuard tunnel: a place any device can report an error to, and any device (or an
        // operator with SSH into the relay) can read from, instead of debugging always needing
        // physical access to whichever device hit the problem. Plain SQLite like everything else
        // here — device_id is stored raw (not resolved to a display name at write time) so a
        // rename after the fact still shows up correctly when read back, same reasoning as
        // directory_entries/DirectoryNameResolver already established for chat.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS diagnostic_logs (
                id                    TEXT PRIMARY KEY NOT NULL,
                device_id             TEXT NOT NULL,
                level                 TEXT NOT NULL,
                message               TEXT NOT NULL,
                context               TEXT NULL,
                exception_details     TEXT NULL,
                created_at_utc        TEXT NOT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_diagnostic_logs_created ON diagnostic_logs(created_at_utc)");

        // Per-device app log (2026-09-26, user's ask: every device's own errors/metrics log lands here
        // automatically, readable by the admin only — members never have to send anything). Raw
        // lines exactly as the app's AppLog wrote them; capped per device+kind, see AppendAppLogLines.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS device_app_logs (
                id                INTEGER PRIMARY KEY AUTOINCREMENT,
                device_id         TEXT NOT NULL,
                kind              TEXT NOT NULL,
                line              TEXT NOT NULL,
                received_at_utc   TEXT NOT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_device_app_logs_device ON device_app_logs(device_id, kind, id)");

        // app_version (2026-10-04, user's own ask: errors must be compared against which app version
        // was actually running when they happened, not just the device's CURRENT version — directory_
        // entries.app_version only ever holds the latest publish, so it can't answer "was this specific
        // error occurrence from before or after the fix shipped"). Same guarded-ALTER + nullable
        // tolerance as every other column added to an existing table in this file.
        if (!ColumnExists(connection, "device_app_logs", "app_version"))
            Execute(connection, "ALTER TABLE device_app_logs ADD COLUMN app_version TEXT NULL");

        // Logbook catalog sync (2026-09-10) — see ILogbookCatalogSyncService's own remarks for why
        // this is plaintext (reference/protocol content, not patient data) and device-authenticated
        // rather than admin-gated. Upsert-by-id (see UpsertLogbookChecklist/UpsertLogbookProcedureType)
        // rather than insert-only, so a future edit-and-republish doesn't need a separate code path —
        // nothing calls that yet, but the shape costs nothing extra today.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS logbook_checklists (
                id                TEXT PRIMARY KEY NOT NULL,
                name              TEXT NOT NULL,
                items_json        TEXT NOT NULL,
                created_at_utc    TEXT NOT NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS logbook_procedure_types (
                id                TEXT PRIMARY KEY NOT NULL,
                name              TEXT NOT NULL,
                abbreviation      TEXT NOT NULL DEFAULT '',
                category          TEXT NOT NULL,
                created_at_utc    TEXT NOT NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);
        // Shared company phone/extension directory (2026-09-20) — same device-authenticated,
        // not-admin-gated, plaintext-on-purpose shape as the two logbook_* tables right above (see
        // SharedContact's own remarks): this is reference/contact data, not a clinical document.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS shared_contacts (
                id                TEXT PRIMARY KEY NOT NULL,
                display_name      TEXT NOT NULL,
                phone             TEXT NULL,
                note              TEXT NULL,
                sort_order        INTEGER NOT NULL,
                created_at_utc    TEXT NOT NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);
        // email (2026-10-08) — used alongside display_name/phone to let a device reconcile its own
        // profile against this list (SettingsViewModel's ARIM-matching save flow). Same guarded-ALTER
        // pattern as device_policy.document_reviewer above (SQLite has no ADD COLUMN IF NOT EXISTS).
        if (!ColumnExists(connection, "shared_contacts", "email"))
            Execute(connection, "ALTER TABLE shared_contacts ADD COLUMN email TEXT NULL");
        // Identity backup (2026-09-29, disaster recovery — see IIdentityBackupService's own remarks).
        // lookup_key is SHA-256(email+passphrase), computed CLIENT-SIDE only — this relay never sees
        // the email or passphrase themselves, just this derived key and an envelope it cannot decrypt
        // (AES-256-GCM, keyed by a PBKDF2 derivation of that same passphrase, also never sent here).
        // Deliberately unauthenticated, same accepted tradeoff as activation_requests below: a device
        // that just lost its local data has no device credential left to authenticate with.
        // Document download audit log (2026-09-30, user's own ask: "bude log kdo co kdy stahl podle
        // dokumentu vyhledatelny") — one row per "Stáhnout" tap in DocumentViewerPage. Device-authed
        // to WRITE (any already-activated device, same trust model as /contacts), admin-secret to
        // READ/search (see /admin/document-downloads) — a download log is exactly the kind of thing
        // only an admin/the institution should be able to browse, not every other device.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS document_downloads (
                id                      TEXT PRIMARY KEY NOT NULL,
                device_id               TEXT NOT NULL,
                display_name            TEXT NOT NULL,
                document_title          TEXT NOT NULL,
                source_library_file_id  TEXT NULL,
                downloaded_at_utc       TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS identity_backups (
                lookup_key        TEXT PRIMARY KEY NOT NULL,
                envelope_json     TEXT NOT NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);
        // 2026-11-22 (Verze B): which person a backup belongs to. Set only when the upload was made by an authenticated
        // device (the e-mail the admin approved for it), so "I know the lookup key of a backup owned by THIS e-mail" is
        // proof of knowing that account's password — see IsIdentityBackupOwnedBy and POST /activation/request.
        if (!ColumnExists(connection, "identity_backups", "owner_email"))
            Execute(connection, "ALTER TABLE identity_backups ADD COLUMN owner_email TEXT NULL");
        // 2026-12-20 (user: "system na obnoveni hesla", identity checked by an admin-issued one-time code): a forgotten PC
        // profile / account password. status: Pending (waits for an admin) -> Issued (code given, 30 min, 5 tries) -> Used;
        // or Rejected / Expired / Locked / Superseded (a newer request of the same e-mail). Only the code's hash is stored.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS password_reset_requests (
                id               TEXT PRIMARY KEY NOT NULL,
                email            TEXT NOT NULL,
                profile_name     TEXT NOT NULL,
                status           TEXT NOT NULL,
                code_hash        TEXT NULL,
                attempts         INTEGER NOT NULL DEFAULT 0,
                created_at_utc   TEXT NOT NULL,
                expires_at_utc   TEXT NULL
            )
            """);
        // 2026-12-26: the request is now auto-issued and pushed to the person's own device(s) over the websocket
        // (see CreatePasswordResetRequest) instead of waiting on an admin; this records whether that push had
        // anywhere to go at all, so the admin is still notified for the rare request with no matching device.
        if (!ColumnExists(connection, "password_reset_requests", "push_delivered"))
            Execute(connection, "ALTER TABLE password_reset_requests ADD COLUMN push_delivered INTEGER NOT NULL DEFAULT 0");
        // 2026-11-22 (Verze B): the sealed history of a person's encrypted chats. The relay only ever holds an opaque blob
        // (AES-GCM under an Argon2id key derived from e-mail + account password on the device) plus the one before it, kept
        // so a bad upload can never destroy the only good copy.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS chat_history_backups (
                lookup_id         TEXT PRIMARY KEY NOT NULL,
                owner_email       TEXT NOT NULL,
                blob              BLOB NOT NULL,
                previous_blob     BLOB NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);
        // Shared company workplace catalog (2026-09-20, NOTIFICATION_HUB_SPEC.md Phase 5) — same
        // reference-catalog shape as shared_contacts right above; the personal day-by-day schedule
        // that references these by id/name snapshot stays local per-device (see WorkAssignment's
        // own remarks), only the list of possible workplace NAMES is shared/company-wide.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS workplaces (
                id                TEXT PRIMARY KEY NOT NULL,
                name              TEXT NOT NULL,
                description       TEXT NULL,
                created_at_utc    TEXT NOT NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);
        // Additive column for a relay data directory that already has this table from before
        // 2026-09-10 — SQLite has no "ADD COLUMN IF NOT EXISTS", so this is guarded by checking
        // pragma_table_info first; a fresh CREATE TABLE above already includes it, so this is a
        // no-op there.
        var hasAbbreviationColumn = false;
        using (var checkCommand = connection.CreateCommand())
        {
            checkCommand.CommandText = "SELECT COUNT(*) FROM pragma_table_info('logbook_procedure_types') WHERE name = 'abbreviation'";
            hasAbbreviationColumn = Convert.ToInt64(checkCommand.ExecuteScalar()) > 0;
        }
        if (!hasAbbreviationColumn)
            Execute(connection, "ALTER TABLE logbook_procedure_types ADD COLUMN abbreviation TEXT NOT NULL DEFAULT ''");

        // Live sál status board (2026-10-13, user's own ask on Nástěnka). One row per workplace that
        // currently HAS a status set (not every workplace — a sál nobody has touched yet just has no
        // row, same "absence means not managed yet" shape as device_policy above). workplace_name is a
        // snapshot (same reasoning as workplaces/WorkAssignment's own), updated_by_device_id resolves
        // against the CURRENT directory on read, same COALESCE pattern as GetBoardPosts.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS room_status (
                workplace_id          TEXT PRIMARY KEY NOT NULL,
                workplace_name        TEXT NOT NULL,
                status_text           TEXT NOT NULL,
                updated_by_device_id  TEXT NOT NULL,
                updated_at_utc        TEXT NOT NULL
            )
            """);
        // note_text (2026-10-14, user's own ask): a second, independently-curated field on the same
        // row - "posledni uzavreni salu, posledni vykon, sal pokracuje do sluzby" - picked from its
        // own admin/modifier list (room_status_notes below), same editability as status_text itself.
        // Guarded ALTER, same reasoning as logbook_procedure_types.abbreviation above.
        if (!ColumnExists(connection, "room_status", "note_text"))
            Execute(connection, "ALTER TABLE room_status ADD COLUMN note_text TEXT NOT NULL DEFAULT ''");

        // The curated set of status VALUES a sál's picker may offer (Admin/Modifier only, relay-
        // enforced — see the /room-status/options endpoint). Saved as a full replace (delete-all +
        // re-insert with fresh sort_order), not row-by-row CRUD — this list is small and edited as a
        // whole by one admin at a time, same tradeoff already made for AssignmentColorCatalog-style
        // settings elsewhere, just relay-backed instead of per-device Preferences here.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS room_status_options (
                id            TEXT PRIMARY KEY NOT NULL,
                text          TEXT NOT NULL,
                sort_order    INTEGER NOT NULL
            )
            """);

        // The curated set of NOTE values a sál's second picker may offer (2026-10-14, user's own
        // ask: "posledni uzavreni salu, posledni vykon, sal pokracuje do sluzby atd... tyto poznamky
        // nadefinuje admin nebo modifer") - same shape and same Admin/Modifier-only replace-all
        // write as room_status_options above, just a separate curated list since a note and a status
        // are independent choices on the same row.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS room_status_notes (
                id            TEXT PRIMARY KEY NOT NULL,
                text          TEXT NOT NULL,
                sort_order    INTEGER NOT NULL
            )
            """);

        // Remote config / feature flags (2026-11-21, user's own ask — see
        // plans/ACCOUNTS_MULTIDEVICE_PLAN.md's Milestone F: "fewer rebuilds per change"). A plain
        // key/value store any already-activated device reads whole via GET /config (polled on
        // launch, short-TTL client cache — see IRemoteConfigService's own remarks) and only an admin
        // writes via POST /admin/config (X-Admin-Secret, same gate as every other /admin/* route).
        // Deliberately untyped TEXT values (not bool/int columns) — the client decides how to parse
        // each key it actually knows about, so a brand-new flag never needs a schema change here.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS remote_config (
                key               TEXT PRIMARY KEY NOT NULL,
                value             TEXT NOT NULL,
                updated_at_utc    TEXT NOT NULL
            )
            """);

        // Person invitations (2026-11-21, user's own ask: "jednoduche predani apky a vytvoreni uctu ... musi to
        // fungovat") — an admin names a person + e-mail, the relay mints an unguessable token behind a link/QR, and
        // the invited person's first activation request carries it: a valid, unexpired, unused token for THAT e-mail
        // approves the request on the spot (no admin click). Only the SHA-256 of the token is stored, so a copy of
        // relay.db3 never yields a usable link. Additive table; an old client never sends a token and is unaffected.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS person_invites (
                token_hash            TEXT PRIMARY KEY NOT NULL,
                email                 TEXT NOT NULL,
                display_name          TEXT NOT NULL,
                role                  INTEGER NOT NULL DEFAULT 1,
                created_by_device_id  TEXT NULL,
                created_at_utc        TEXT NOT NULL,
                expires_at_utc        TEXT NOT NULL,
                consumed_at_utc       TEXT NULL
            )
            """);

        // Unencrypted chat (2026-11-21, plans/ACCOUNTS_MULTIDEVICE_PLAN.md Milestone C) — a classic server-stored chat,
        // deliberately NOT end-to-end encrypted (the user's own split: encrypted chat stays bound to one device, this
        // one must show up on every device of a person). Plain text on purpose — the relay can read it, unlike the
        // outbox. A member is stored as the device the chat was addressed to; every device of the same person
        // (GetSiblingDevices) sees the chat too, so a new phone gets the whole history with no sync protocol.
        // seq (AUTOINCREMENT) is the clients' monotonic "give me what's new" cursor.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS plain_chats (
                id                    TEXT PRIMARY KEY NOT NULL,
                title                 TEXT NULL,
                is_group              INTEGER NOT NULL,
                created_by_device_id  TEXT NOT NULL,
                created_at_utc        TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS plain_chat_members (
                chat_id           TEXT NOT NULL,
                member_device_id  TEXT NOT NULL,
                added_at_utc      TEXT NOT NULL,
                PRIMARY KEY (chat_id, member_device_id)
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_plain_chat_members_device ON plain_chat_members(member_device_id)");
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS plain_messages (
                seq               INTEGER PRIMARY KEY AUTOINCREMENT,
                id                TEXT NOT NULL UNIQUE,
                chat_id           TEXT NOT NULL,
                sender_device_id  TEXT NOT NULL,
                body              TEXT NOT NULL,
                created_at_utc    TEXT NOT NULL
            )
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_plain_messages_chat ON plain_messages(chat_id, seq)");
        // 2026-11-23 (Verze B): who was removed from the community, so an admin can bring them back with an invitation.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS removed_members (
                id              INTEGER PRIMARY KEY AUTOINCREMENT,
                display_name    TEXT NOT NULL,
                email           TEXT NULL,
                role            INTEGER NULL,
                removed_at_utc  TEXT NOT NULL
            )
            """);
        // 2026-11-28: admin announcements (one-way). A device keeps being shown an announcement until it acknowledges it
        // (one row in system_message_acks per device); an expired one is no longer offered.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS system_messages (
                id              TEXT PRIMARY KEY NOT NULL,
                title           TEXT NOT NULL,
                body            TEXT NOT NULL,
                level           INTEGER NOT NULL,
                created_at_utc  TEXT NOT NULL,
                expires_at_utc  TEXT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS system_message_acks (
                message_id      TEXT NOT NULL,
                device_id       TEXT NOT NULL,
                acked_at_utc    TEXT NOT NULL,
                PRIMARY KEY (message_id, device_id)
            )
            """);
        // 2026-11-29: the Oznámení archive in Chaty — tabs/folders (a tree) and the notices in them. The text is ciphertext
        // (shared community key, like the board); who may write is decided by the endpoints (Admin/Modifier).
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS notice_sections (
                id              TEXT PRIMARY KEY NOT NULL,
                parent_id       TEXT NULL,
                name            TEXT NOT NULL,
                sort_order      INTEGER NOT NULL,
                created_at_utc  TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS notices (
                id               TEXT PRIMARY KEY NOT NULL,
                section_id       TEXT NULL,
                content_blob     TEXT NOT NULL,
                important        INTEGER NOT NULL DEFAULT 0,
                created_at_utc   TEXT NOT NULL,
                updated_at_utc   TEXT NOT NULL,
                expires_at_utc   TEXT NULL,
                author_device_id TEXT NOT NULL
            )
            """);
        // 2026-11-23 (Verze B): a file of any type attached to a plain-chat message. The bytes live on disk
        // (PlainAttachmentsDirectory, named by attachment id), the row only remembers the id, the original name and the size.
        if (!ColumnExists(connection, "plain_messages", "attachment_id"))
        {
            Execute(connection, "ALTER TABLE plain_messages ADD COLUMN attachment_id TEXT NULL");
            Execute(connection, "ALTER TABLE plain_messages ADD COLUMN attachment_name TEXT NULL");
            Execute(connection, "ALTER TABLE plain_messages ADD COLUMN attachment_size INTEGER NULL");
        }

        // Device recovery tokens (2026-11-03, public-HTTPS security audit): /self-register used to need
        // no credential at all — "reachable on the VPN/LAN" WAS the credential, which stops being true
        // once the relay is reachable over the public internet. A fresh, high-entropy token is minted by
        // CreateDevice alongside every device secret (so every existing issuance path — /register,
        // /admin/devices, /activation/request's approval, self-register itself — covers this with no
        // extra call) and stored ONLY as a SHA-256 hash here, never raw. token_hash is the lookup key
        // (not salted — this is 256 bits of pure randomness, not a low-entropy password, so a rainbow
        // table buys an attacker nothing; a plain hash lets TryConsumeRecoveryToken look it up directly
        // instead of scanning every row with a random salt). One-time use: TryConsumeRecoveryToken
        // deletes the row it matches, and SelfRegisterAsync is handed a fresh replacement token together
        // with its fresh device secret, so a legitimate device always has an unused token on hand for
        // next time. Deliberately NOT tied to devices.id by a foreign key — an admin's own deliberate
        // DeregisterDevice (hard delete, see its own remarks) is a separate, unrelated action; whether a
        // presented recovery token should still work for a device the admin just removed is a judgment
        // call left to whoever operates this relay, not hard-coded here either way.
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS device_recovery_tokens (
                token_hash      TEXT PRIMARY KEY NOT NULL,
                display_name    TEXT NOT NULL,
                created_at_utc  TEXT NOT NULL
            )
            """);
        // 2026-11-18: a token now knows its device, so deregistering a member also takes away its silent way back in
        // (/self-register). Existing tokens are matched to their device by name where that is unambiguous.
        if (!ColumnExists(connection, "device_recovery_tokens", "device_id"))
        {
            Execute(connection, "ALTER TABLE device_recovery_tokens ADD COLUMN device_id TEXT NULL");
            Execute(connection, """
                UPDATE device_recovery_tokens
                   SET device_id = (SELECT d.id FROM devices d WHERE d.display_name = device_recovery_tokens.display_name)
                 WHERE device_id IS NULL
                   AND (SELECT count(*) FROM devices d WHERE d.display_name = device_recovery_tokens.display_name) = 1
                """);
        }

        // activation_requests.device_recovery_token mirrors device_secret right above (same column,
        // same reasoning: PLAINTEXT and recoverable, because this is the one-shot channel that hands the
        // still-unregistered device its token at all — ActivationStatusResponse reads it back once).
        if (!ColumnExists(connection, "activation_requests", "device_recovery_token"))
            Execute(connection, "ALTER TABLE activation_requests ADD COLUMN device_recovery_token TEXT NULL");
    }

    public string CreateInvite(string? displayNameHint, TimeSpan validFor, out DateTimeOffset expiresAtUtc)
    {
        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        expiresAtUtc = DateTimeOffset.UtcNow.Add(validFor);

        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO invites (code, display_name_hint, expires_at_utc, consumed_at_utc) VALUES (@code, @hint, @expires, NULL)",
            ("@code", code), ("@hint", (object?)displayNameHint ?? DBNull.Value), ("@expires", Format(expiresAtUtc)));

        return code;
    }

    /// <summary>Validates and atomically consumes an invite code. Returns the stored display-name hint (may be null) if valid, or null if the code doesn't exist, is already used, or has expired.</summary>
    public bool TryConsumeInvite(string code)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE invites
            SET consumed_at_utc = @now
            WHERE code = @code AND consumed_at_utc IS NULL AND expires_at_utc > @now
            """;
        command.Parameters.AddWithValue("@code", code);
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        return command.ExecuteNonQuery() > 0;
    }

    private static string HashInviteToken(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim())));

    /// <summary>Mints a person invitation (see <c>person_invites</c>' schema remarks). The returned token is the only copy — just its hash is stored. Base64url so it drops straight into a URL path.</summary>
    public string CreatePersonInvite(string displayName, string email, int role, Guid? createdByDeviceId, TimeSpan validFor, out DateTimeOffset expiresAtUtc)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        expiresAtUtc = DateTimeOffset.UtcNow.Add(validFor);

        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO person_invites (token_hash, email, display_name, role, created_by_device_id, created_at_utc, expires_at_utc, consumed_at_utc) VALUES (@hash, @email, @name, @role, @by, @now, @expires, NULL)",
            ("@hash", HashInviteToken(token)), ("@email", email.Trim().ToLowerInvariant()), ("@name", displayName.Trim()), ("@role", role),
            ("@by", createdByDeviceId is { } id ? id.ToString() : DBNull.Value),
            ("@now", Format(DateTimeOffset.UtcNow)), ("@expires", Format(expiresAtUtc)));
        return token;
    }

    /// <summary>Invitations that can still be used (unused, unexpired), newest first — what an admin sees and may revoke. The id is the stored token hash: it identifies the row without revealing a usable link.</summary>
    public IReadOnlyList<OpenPersonInviteRecord> ListOpenPersonInvites()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT token_hash, display_name, email, role, created_at_utc, expires_at_utc FROM person_invites WHERE consumed_at_utc IS NULL AND expires_at_utc > @now ORDER BY created_at_utc DESC";
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = command.ExecuteReader();
        var result = new List<OpenPersonInviteRecord>();
        while (reader.Read())
            result.Add(new OpenPersonInviteRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
                DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(5), System.Globalization.CultureInfo.InvariantCulture)));
        return result;
    }

    /// <summary>Withdraws a still-open invitation (its link stops working at once). False when it does not exist or was already used.</summary>
    public bool RevokePersonInvite(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM person_invites WHERE token_hash = @id AND consumed_at_utc IS NULL";
        command.Parameters.AddWithValue("@id", id.Trim());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Read-only look at a still-valid (unused, unexpired) invitation — never consumes it. Null when unknown, used or expired.</summary>
    public PersonInviteRecord? PeekPersonInvite(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128) return null;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT display_name, email, expires_at_utc FROM person_invites WHERE token_hash = @hash AND consumed_at_utc IS NULL AND expires_at_utc > @now";
        command.Parameters.AddWithValue("@hash", HashInviteToken(token));
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new PersonInviteRecord(reader.GetString(0), reader.GetString(1), DateTimeOffset.Parse(reader.GetString(2), System.Globalization.CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>Atomically consumes a valid invitation, but only for the e-mail it was issued for — a token forwarded to someone typing a different e-mail does nothing. Returns the role the admin chose, or null when nothing was consumed. Same race-safe single-UPDATE shape as <see cref="TryConsumeInvite"/> (RETURNING makes the role read part of that one statement).</summary>
    public int? TryConsumePersonInvite(string token, string email)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128 || string.IsNullOrWhiteSpace(email)) return null;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE person_invites
            SET consumed_at_utc = @now
            WHERE token_hash = @hash AND email = @email AND consumed_at_utc IS NULL AND expires_at_utc > @now
            RETURNING role
            """;
        command.Parameters.AddWithValue("@hash", HashInviteToken(token));
        command.Parameters.AddWithValue("@email", email.Trim().ToLowerInvariant());
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = command.ExecuteReader();
        return reader.Read() ? reader.GetInt32(0) : null;
    }

    /// <summary>Stores an already-created WireGuard client's config behind a one-time pickup code — see <c>wireguard_pickup_codes</c>'s own schema remarks.</summary>
    public string CreateWireGuardPickupCode(string configText, string memberName, TimeSpan validFor)
    {
        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var expiresAtUtc = DateTimeOffset.UtcNow.Add(validFor);

        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO wireguard_pickup_codes (code, config_text, member_name, created_at_utc, expires_at_utc, consumed_at_utc) VALUES (@code, @config, @name, @now, @expires, NULL)",
            ("@code", code), ("@config", configText), ("@name", memberName),
            ("@now", Format(DateTimeOffset.UtcNow)), ("@expires", Format(expiresAtUtc)));

        return code;
    }

    /// <summary>Validates and atomically consumes a WireGuard pickup code (same race-safe single-UPDATE shape as <see cref="TryConsumeInvite"/>). Returns the stored .conf content + the member name it was created for if valid, or null if the code doesn't exist, is already used, or has expired.</summary>
    public (string ConfigText, string MemberName)? TryConsumeWireGuardPickupCode(string code)
    {
        using var connection = OpenConnection();
        using var selectCommand = connection.CreateCommand();
        selectCommand.CommandText = "SELECT config_text, member_name FROM wireguard_pickup_codes WHERE code = @code AND consumed_at_utc IS NULL AND expires_at_utc > @now";
        selectCommand.Parameters.AddWithValue("@code", code);
        selectCommand.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = selectCommand.ExecuteReader();
        if (!reader.Read()) return null;
        var configText = reader.GetString(0);
        var memberName = reader.GetString(1);
        reader.Close();

        using var updateCommand = connection.CreateCommand();
        updateCommand.CommandText = "UPDATE wireguard_pickup_codes SET consumed_at_utc = @now WHERE code = @code AND consumed_at_utc IS NULL";
        updateCommand.Parameters.AddWithValue("@code", code);
        updateCommand.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        // A second concurrent request for the same code lost the race to claim it - never hand out
        // the same real WireGuard identity twice, even if both requests read the config in the tiny
        // window before either one's UPDATE committed.
        return updateCommand.ExecuteNonQuery() > 0 ? (configText, memberName) : null;
    }

    /// <summary>
    /// Read-only check for a pickup code's validity (2026-10-08, user's own ask: a single clickable
    /// link that serves a pre-filled .bat instead of making someone type a 20-char code by hand).
    /// Unlike <see cref="TryConsumeWireGuardPickupCode"/>, this never consumes the code — it only lets
    /// the download route decide whether to hand out a customized .bat or a 404, so a stale/expired
    /// link fails immediately instead of silently serving a script that will fail later when it
    /// actually tries to redeem the code.
    /// </summary>
    public bool IsWireGuardPickupCodeValid(string code)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM wireguard_pickup_codes WHERE code = @code AND consumed_at_utc IS NULL AND expires_at_utc > @now";
        command.Parameters.AddWithValue("@code", code);
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = command.ExecuteReader();
        return reader.Read();
    }

    /// <summary>Records a freshly-created wg-easy peer as unconfirmed — see <c>pending_wireguard_peers</c>'s own schema remarks.</summary>
    public void AddPendingWireGuardPeer(string wgClientId, string name)
    {
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT OR REPLACE INTO pending_wireguard_peers (wg_client_id, name, created_at_utc) VALUES (@id, @name, @now)",
            ("@id", wgClientId), ("@name", name), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    public void RemovePendingWireGuardPeer(string wgClientId)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM pending_wireguard_peers WHERE wg_client_id = @id", ("@id", wgClientId));
    }

    /// <summary>The wg-easy peer already linked to this device, if any — see <c>device_wireguard_peers</c>'s own schema remarks.</summary>
    public string? GetDeviceWireGuardClientId(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT wg_client_id FROM device_wireguard_peers WHERE device_id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        using var reader = command.ExecuteReader();
        return reader.Read() ? reader.GetString(0) : null;
    }

    public void SetDeviceWireGuardClientId(Guid deviceId, string wgClientId)
    {
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT OR REPLACE INTO device_wireguard_peers (device_id, wg_client_id, created_at_utc) VALUES (@device, @wg, @now)",
            ("@device", deviceId.ToString()), ("@wg", wgClientId), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>Every pending peer older than <paramref name="olderThanUtc"/> — <see cref="WireGuardOnboardingSweepService"/> decides per-entry whether a matching device actually showed up before deleting it from wg-easy.</summary>
    public IReadOnlyList<(string WgClientId, string Name, DateTimeOffset CreatedAtUtc)> GetStalePendingWireGuardPeers(DateTimeOffset olderThanUtc)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT wg_client_id, name, created_at_utc FROM pending_wireguard_peers WHERE created_at_utc < @cutoff";
        command.Parameters.AddWithValue("@cutoff", Format(olderThanUtc));
        var results = new List<(string, string, DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add((reader.GetString(0), reader.GetString(1), DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
        return results;
    }

    /// <summary>Whether any device was registered in the given window — the onboarding-succeeded signal <see cref="WireGuardOnboardingSweepService"/> checks before deleting an unconfirmed peer.</summary>
    public bool AnyDeviceCreatedBetween(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM devices WHERE created_at_utc >= @from AND created_at_utc <= @to";
        command.Parameters.AddWithValue("@from", Format(fromUtc));
        command.Parameters.AddWithValue("@to", Format(toUtc));
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    /// <summary>
    /// Every registered device, joined against its directory entry (if any — gives staleness, the
    /// same signal <c>DirectoryActiveWindow</c> already uses to hide a dead identity from the member
    /// picker) and its pending outbox queue depth (2.1, 2026-09-17) — lets an admin actually SEE which
    /// devices are stale/dead instead of only discovering it mid-incident. This is the exact shape of
    /// the original ghost-identity incident: a wiped/reinstalled device left 120 frames permanently
    /// stuck in <c>outbox</c> for a recipient that would never come back, discoverable at the time only
    /// by SSHing into the Pi and querying SQLite directly.
    /// </summary>
    public IReadOnlyList<RegisteredDeviceRecord> GetAllDevicesWithStatus()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id, d.display_name, d.created_at_utc,
                   dir.display_name AS directory_display_name, dir.updated_at_utc AS last_active_at_utc,
                   dir.platform AS platform, dir.arim_contact_id AS arim_contact_id, sc.display_name AS arim_contact_name,
                   (SELECT COUNT(*) FROM outbox o WHERE o.recipient_device_id = d.id) AS pending_outbox_count
            FROM devices d
            LEFT JOIN directory_entries dir ON dir.device_id = d.id
            LEFT JOIN shared_contacts sc ON sc.id = dir.arim_contact_id
            ORDER BY d.created_at_utc DESC
            """;

        var results = new List<RegisteredDeviceRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new RegisteredDeviceRecord(
                Guid.Parse((string)reader["id"]),
                (string)reader["display_name"],
                DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
                reader["directory_display_name"] is DBNull ? null : (string)reader["directory_display_name"],
                reader["last_active_at_utc"] is DBNull ? null : DateTimeOffset.Parse((string)reader["last_active_at_utc"], CultureInfo.InvariantCulture),
                Convert.ToInt32((long)reader["pending_outbox_count"]),
                reader["platform"] is DBNull ? null : (string)reader["platform"],
                reader["arim_contact_id"] is DBNull ? null : Guid.Parse((string)reader["arim_contact_id"]),
                reader["arim_contact_name"] is DBNull ? null : (string)reader["arim_contact_name"]));
        }
        return results;
    }

    /// <summary>
    /// Deregisters a device entirely (2.1, 2026-09-17): deletes its <c>devices</c> row (so it can no
    /// longer authenticate), its <c>directory_entries</c> row (so it silently drops out of every other
    /// device's member picker/directory — no separate "who's this affect" step needed, the directory
    /// is already always-rebuilt-live per device), and purges every <c>outbox</c> row still queued for
    /// it as recipient (exactly the stuck-forever queue the original incident left behind). Idempotent
    /// — deregistering an already-gone or never-existing id is a harmless no-op, not an error, so a
    /// double-tap or a stale admin list never throws.
    /// <para>
    /// 2026-11-18 (a removed member still "hung" on the relay: his role, e-mail link, library-key copy, approved
    /// activation request and logs all stayed, and his VPN profile kept working): everything tied to the device goes
    /// too — role/policy, e-mail link, wrapped library key, its activation request, its WireGuard link — and its own
    /// logs are moved into <c>archive/deregistered</c> next to the database first. Works on an id whose
    /// <c>devices</c> row is already gone, so an earlier, partial deregistration can be finished by running it again.
    /// Returns the wg-easy peer ids that belonged to the device, for the caller to disable.
    /// </para>
    /// </summary>
    public IReadOnlyList<string> DeregisterDevice(Guid deviceId)
    {
        var id = deviceId.ToString();
        using var connection = OpenConnection();
        ArchiveDeviceLogs(connection, deviceId);
        RememberRemovedMember(connection, deviceId);

        var wgClients = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT wg_client_id FROM device_wireguard_peers WHERE device_id = @id";
            command.Parameters.AddWithValue("@id", id);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                wgClients.Add(reader.GetString(0));
        }

        using var transaction = connection.BeginTransaction();
        foreach (var sql in new[]
        {
            "DELETE FROM outbox WHERE recipient_device_id = @id",
            "DELETE FROM directory_entries WHERE device_id = @id",
            "DELETE FROM devices WHERE id = @id",
            "DELETE FROM device_policy WHERE device_id = @id",
            "DELETE FROM device_emails WHERE device_id = @id",
            "DELETE FROM wrapped_library_keys WHERE recipient_device_id = @id",
            "DELETE FROM activation_requests WHERE assigned_device_id = @id",
            "DELETE FROM device_wireguard_peers WHERE device_id = @id",
            "DELETE FROM device_app_logs WHERE device_id = @id",
            "DELETE FROM diagnostic_logs WHERE device_id = @id",
            // ...and its silent way back in: no /self-register with this device's recovery token.
            "DELETE FROM device_recovery_tokens WHERE device_id = @id",
        })
            Execute(connection, transaction, sql, ("@id", id));
        // Housekeeping: a parked onboarding role is only ever honoured within 48 h (TryConsumePendingMemberRole).
        Execute(connection, transaction, "DELETE FROM pending_member_roles WHERE created_at_utc < @cutoff",
            ("@cutoff", Format(DateTimeOffset.UtcNow - TimeSpan.FromHours(48))));
        transaction.Commit();
        return wgClients;
    }

    /// <summary>
    /// Notes who a deregistered device belonged to (name, e-mail, role) BEFORE its rows are deleted (2026-11-23, Verze B), so an
    /// admin can invite the person back with one tap instead of retyping. Only a device that still has its <c>devices</c> row
    /// is noted (re-running a half-finished deregistration must not add a second line), and a person who already has another
    /// device is not "removed" at all — only the last device counts.
    /// </summary>
    private static void RememberRemovedMember(SqliteConnection connection, Guid deviceId)
    {
        string? name;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COALESCE((SELECT display_name FROM directory_entries WHERE device_id = @id), display_name) FROM devices WHERE id = @id";
            command.Parameters.AddWithValue("@id", deviceId.ToString());
            name = command.ExecuteScalar() as string;
        }
        if (string.IsNullOrWhiteSpace(name)) return;

        var email = GetMemberEmail(connection, deviceId);
        if (!string.IsNullOrWhiteSpace(email))
        {
            using var others = connection.CreateCommand();
            others.CommandText = "SELECT COUNT(*) FROM device_emails WHERE LOWER(TRIM(email)) = @email AND device_id <> @id";
            others.Parameters.AddWithValue("@email", email);
            others.Parameters.AddWithValue("@id", deviceId.ToString());
            if (Convert.ToInt32(others.ExecuteScalar()) > 0) return;
        }

        object role = DBNull.Value;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT role FROM device_policy WHERE device_id = @id";
            command.Parameters.AddWithValue("@id", deviceId.ToString());
            if (command.ExecuteScalar() is { } stored and not DBNull) role = Convert.ToInt32(stored);
        }

        Execute(connection,
            "INSERT INTO removed_members (display_name, email, role, removed_at_utc) VALUES (@name, @email, @role, @now)",
            ("@name", name), ("@email", (object?)email ?? DBNull.Value), ("@role", role), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    public IReadOnlyList<RemovedMemberRecord> ListRemovedMembers()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, display_name, email, role, removed_at_utc FROM removed_members ORDER BY removed_at_utc DESC LIMIT 100";
        using var reader = command.ExecuteReader();
        var result = new List<RemovedMemberRecord>();
        while (reader.Read())
            result.Add(new RemovedMemberRecord(reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture)));
        return result;
    }

    public bool ForgetRemovedMember(long id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM removed_members WHERE id = @id";
        command.Parameters.AddWithValue("@id", id);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Resets an account's password-protected backups (2026-11-23, Verze B): the identity backup and the chat-history backup
    /// that devices of <paramref name="email"/> uploaded. After that nobody — not even a device that knows the old password — can
    /// restore from them, so a further device must go through the admin's approval and the person sets a NEW password.
    /// Returns how many backups were removed.
    /// </summary>
    public int ResetAccountBackups(string email)
    {
        var normalized = email.Trim().ToLowerInvariant();
        using var connection = OpenConnection();
        var removed = 0;
        foreach (var sql in new[]
        {
            "DELETE FROM identity_backups WHERE owner_email = @email",
            "DELETE FROM chat_history_backups WHERE owner_email = @email",
        })
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@email", normalized);
            removed += command.ExecuteNonQuery();
        }
        return removed;
    }

    // ---- Admin announcements (2026-11-28) ----

    public AnnouncementRecord CreateAnnouncement(string title, string body, int level, TimeSpan? validFor)
    {
        var now = DateTimeOffset.UtcNow;
        var record = new AnnouncementRecord(Guid.NewGuid(), title, body, level, now, validFor is { } v ? now.Add(v) : null);
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO system_messages (id, title, body, level, created_at_utc, expires_at_utc) VALUES (@id, @title, @body, @level, @created, @expires)",
            ("@id", record.Id.ToString()), ("@title", title), ("@body", body), ("@level", level), ("@created", Format(now)),
            ("@expires", record.ExpiresAtUtc is { } e ? Format(e) : (object)DBNull.Value));
        return record;
    }

    /// <summary>What a device still has to acknowledge: not expired, not yet acknowledged by THIS device, oldest first.</summary>
    public IReadOnlyList<AnnouncementRecord> ListPendingAnnouncements(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.title, m.body, m.level, m.created_at_utc, m.expires_at_utc
            FROM system_messages m
            WHERE (m.expires_at_utc IS NULL OR m.expires_at_utc > @now)
              AND NOT EXISTS (SELECT 1 FROM system_message_acks a WHERE a.message_id = m.id AND a.device_id = @device)
            ORDER BY m.created_at_utc ASC
            LIMIT 20
            """;
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@device", deviceId.ToString());
        using var reader = command.ExecuteReader();
        var result = new List<AnnouncementRecord>();
        while (reader.Read())
            result.Add(ReadAnnouncement(reader));
        return result;
    }

    /// <summary>Everything still valid (not expired, not withdrawn) with whether THIS device already acknowledged it — the history the Chaty screen lists. Newest first.</summary>
    public IReadOnlyList<(AnnouncementRecord Announcement, bool Acknowledged)> ListAnnouncementHistory(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.title, m.body, m.level, m.created_at_utc, m.expires_at_utc,
                   EXISTS (SELECT 1 FROM system_message_acks a WHERE a.message_id = m.id AND a.device_id = @device)
            FROM system_messages m
            WHERE (m.expires_at_utc IS NULL OR m.expires_at_utc > @now)
            ORDER BY m.created_at_utc DESC
            LIMIT 50
            """;
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@device", deviceId.ToString());
        using var reader = command.ExecuteReader();
        var result = new List<(AnnouncementRecord, bool)>();
        while (reader.Read())
            result.Add((ReadAnnouncement(reader), reader.GetInt32(6) != 0));
        return result;
    }

    public bool AcknowledgeAnnouncement(Guid id, Guid deviceId)
    {
        using var connection = OpenConnection();
        using var exists = connection.CreateCommand();
        exists.CommandText = "SELECT 1 FROM system_messages WHERE id = @id";
        exists.Parameters.AddWithValue("@id", id.ToString());
        if (exists.ExecuteScalar() is null) return false;
        Execute(connection,
            "INSERT OR IGNORE INTO system_message_acks (message_id, device_id, acked_at_utc) VALUES (@id, @device, @now)",
            ("@id", id.ToString()), ("@device", deviceId.ToString()), ("@now", Format(DateTimeOffset.UtcNow)));
        return true;
    }

    public IReadOnlyList<AdminAnnouncementRecord> ListAnnouncementsForAdmin()
    {
        using var connection = OpenConnection();
        int deviceCount;
        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM devices";
            deviceCount = Convert.ToInt32(count.ExecuteScalar());
        }
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.title, m.body, m.level, m.created_at_utc, m.expires_at_utc,
                   (SELECT COUNT(*) FROM system_message_acks a WHERE a.message_id = m.id AND a.device_id IN (SELECT id FROM devices))
            FROM system_messages m
            ORDER BY m.created_at_utc DESC
            LIMIT 50
            """;
        using var reader = command.ExecuteReader();
        var result = new List<AdminAnnouncementRecord>();
        while (reader.Read())
        {
            var a = ReadAnnouncement(reader);
            result.Add(new AdminAnnouncementRecord(a.Id, a.Title, a.Body, a.Level, a.CreatedAtUtc, a.ExpiresAtUtc, reader.GetInt32(6), deviceCount));
        }
        return result;
    }

    public bool DeleteAnnouncement(Guid id)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM system_message_acks WHERE message_id = @id", ("@id", id.ToString()));
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM system_messages WHERE id = @id";
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Every registered device — the push after a new announcement goes to all of them.</summary>
    public IReadOnlyList<Guid> ListAllDeviceIds()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM devices";
        using var reader = command.ExecuteReader();
        var result = new List<Guid>();
        while (reader.Read())
            if (Guid.TryParse(reader.GetString(0), out var id)) result.Add(id);
        return result;
    }

    // ---- Oznámení archive (2026-11-29): tabs/folders tree + notices ----

    /// <summary>Tabs → folders → sub-folders: a section may sit at most this deep (1 = a tab).</summary>
    public const int MaxNoticeSectionDepth = 3;

    public IReadOnlyList<NoticeSectionRecord> ListNoticeSections()
    {
        using var connection = OpenConnection();
        return ReadNoticeSections(connection);
    }

    private static List<NoticeSectionRecord> ReadNoticeSections(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, parent_id, name, sort_order FROM notice_sections ORDER BY sort_order, name";
        using var reader = command.ExecuteReader();
        var result = new List<NoticeSectionRecord>();
        while (reader.Read())
            result.Add(new NoticeSectionRecord(Guid.Parse(reader.GetString(0)),
                reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetInt32(3)));
        return result;
    }

    /// <summary>1 for a tab, 2 for a folder in it, … — 0 when the section does not exist (or the chain is broken).</summary>
    private static int NoticeSectionDepth(IReadOnlyList<NoticeSectionRecord> all, Guid id)
    {
        var depth = 0;
        Guid? current = id;
        while (current is { } c && depth <= MaxNoticeSectionDepth + 1)
        {
            var section = all.FirstOrDefault(s => s.Id == c);
            if (section is null) return 0;
            depth++;
            current = section.ParentId;
        }
        return depth;
    }

    /// <summary>How many levels the subtree under (and including) <paramref name="id"/> spans.</summary>
    private static int NoticeSubtreeHeight(IReadOnlyList<NoticeSectionRecord> all, Guid id)
    {
        var children = all.Where(s => s.ParentId == id).Select(s => s.Id).ToList();
        return 1 + (children.Count == 0 ? 0 : children.Max(c => NoticeSubtreeHeight(all, c)));
    }

    /// <summary>Creates a tab (<paramref name="parentId"/> null) or a folder; null when the parent does not exist or the tree would get deeper than <see cref="MaxNoticeSectionDepth"/>.</summary>
    public NoticeSectionRecord? CreateNoticeSection(Guid? parentId, string name)
    {
        using var connection = OpenConnection();
        var all = ReadNoticeSections(connection);
        if (parentId is { } p)
        {
            var parentDepth = NoticeSectionDepth(all, p);
            if (parentDepth == 0 || parentDepth >= MaxNoticeSectionDepth) return null;
        }
        var order = all.Where(s => s.ParentId == parentId).Select(s => s.SortOrder).DefaultIfEmpty(-1).Max() + 1;
        var record = new NoticeSectionRecord(Guid.NewGuid(), parentId, name, order);
        Execute(connection,
            "INSERT INTO notice_sections (id, parent_id, name, sort_order, created_at_utc) VALUES (@id, @parent, @name, @order, @now)",
            ("@id", record.Id.ToString()), ("@parent", parentId is { } pid ? pid.ToString() : (object)DBNull.Value), ("@name", name), ("@order", order), ("@now", Format(DateTimeOffset.UtcNow)));
        return record;
    }

    public bool RenameNoticeSection(Guid id, string name)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE notice_sections SET name = @name WHERE id = @id";
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Moves a section (with everything under it) to another parent, at the end of its siblings. False when it or the target does not exist, the target lies inside the section itself, or the tree would get too deep.</summary>
    public bool MoveNoticeSection(Guid id, Guid? newParentId)
    {
        using var connection = OpenConnection();
        var all = ReadNoticeSections(connection);
        if (all.All(s => s.Id != id)) return false;
        if (newParentId is { } target)
        {
            // The target must exist and must not be the section itself or anything below it.
            Guid? walk = target;
            var guard = 0;
            while (walk is { } w && guard++ < 16)
            {
                if (w == id) return false;
                walk = all.FirstOrDefault(s => s.Id == w)?.ParentId;
            }
            var targetDepth = NoticeSectionDepth(all, target);
            if (targetDepth == 0 || targetDepth + NoticeSubtreeHeight(all, id) > MaxNoticeSectionDepth) return false;
        }
        else if (NoticeSubtreeHeight(all, id) > MaxNoticeSectionDepth)
        {
            return false;
        }
        var order = all.Where(s => s.ParentId == newParentId && s.Id != id).Select(s => s.SortOrder).DefaultIfEmpty(-1).Max() + 1;
        Execute(connection, "UPDATE notice_sections SET parent_id = @parent, sort_order = @order WHERE id = @id",
            ("@parent", newParentId is { } np ? np.ToString() : (object)DBNull.Value), ("@order", order), ("@id", id.ToString()));
        return true;
    }

    /// <summary>Swaps a section with its previous (<paramref name="up"/>) or next sibling; the siblings' order numbers are rewritten 0..n-1.</summary>
    public bool ReorderNoticeSection(Guid id, bool up)
    {
        using var connection = OpenConnection();
        var all = ReadNoticeSections(connection);
        var me = all.FirstOrDefault(s => s.Id == id);
        if (me is null) return false;
        var siblings = all.Where(s => s.ParentId == me.ParentId).ToList(); // already sorted by sort_order, name
        var index = siblings.FindIndex(s => s.Id == id);
        var swapWith = up ? index - 1 : index + 1;
        if (swapWith < 0 || swapWith >= siblings.Count) return true; // already at the edge
        (siblings[index], siblings[swapWith]) = (siblings[swapWith], siblings[index]);
        for (var i = 0; i < siblings.Count; i++)
            Execute(connection, "UPDATE notice_sections SET sort_order = @order WHERE id = @id", ("@order", i), ("@id", siblings[i].Id.ToString()));
        return true;
    }

    /// <summary>Deletes a section; its folders and notices move up to ITS parent (a tab's contents become "Nezařazené"), nothing is lost.</summary>
    public bool DeleteNoticeSection(Guid id)
    {
        using var connection = OpenConnection();
        var all = ReadNoticeSections(connection);
        var me = all.FirstOrDefault(s => s.Id == id);
        if (me is null) return false;
        var parent = me.ParentId is { } p ? (object)p.ToString() : DBNull.Value;
        Execute(connection, "UPDATE notice_sections SET parent_id = @parent WHERE parent_id = @id", ("@parent", parent), ("@id", id.ToString()));
        Execute(connection, "UPDATE notices SET section_id = @parent WHERE section_id = @id", ("@parent", parent), ("@id", id.ToString()));
        Execute(connection, "DELETE FROM notice_sections WHERE id = @id", ("@id", id.ToString()));
        return true;
    }

    public bool NoticeSectionExists(Guid id) => NoticeSectionDepth(ListNoticeSections(), id) > 0;

    /// <summary>Newest first, expired ones included (they stay findable). The author's name is resolved against the current directory.</summary>
    public IReadOnlyList<NoticeRecord> ListNotices(int limit)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.id, n.section_id, n.content_blob, n.important, n.created_at_utc, n.updated_at_utc, n.expires_at_utc, n.author_device_id,
                   COALESCE(e.display_name, d.display_name, 'Neznámý') AS author_name
            FROM notices n
            LEFT JOIN directory_entries e ON e.device_id = n.author_device_id
            LEFT JOIN devices           d ON d.id        = n.author_device_id
            ORDER BY n.created_at_utc DESC
            LIMIT @limit
            """;
        command.Parameters.AddWithValue("@limit", limit);
        using var reader = command.ExecuteReader();
        var result = new List<NoticeRecord>();
        while (reader.Read())
            result.Add(new NoticeRecord(Guid.Parse(reader.GetString(0)),
                reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)),
                reader.GetString(2), reader.GetInt32(3) != 0,
                DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                reader.IsDBNull(6) ? null : DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                Guid.Parse(reader.GetString(7)), reader.GetString(8)));
        return result;
    }

    public Guid CreateNotice(Guid? sectionId, string contentBlob, bool important, DateTimeOffset? expiresAtUtc, Guid authorDeviceId)
    {
        var id = Guid.NewGuid();
        var now = Format(DateTimeOffset.UtcNow);
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO notices (id, section_id, content_blob, important, created_at_utc, updated_at_utc, expires_at_utc, author_device_id) VALUES (@id, @section, @blob, @important, @now, @now, @expires, @author)",
            ("@id", id.ToString()), ("@section", sectionId is { } s ? s.ToString() : (object)DBNull.Value), ("@blob", contentBlob), ("@important", important ? 1 : 0),
            ("@now", now), ("@expires", expiresAtUtc is { } e ? Format(e) : (object)DBNull.Value), ("@author", authorDeviceId.ToString()));
        return id;
    }

    /// <summary>Rewrites a notice (text, folder, important flag, validity); the id, author and creation time stay.</summary>
    public bool UpdateNotice(Guid id, Guid? sectionId, string contentBlob, bool important, DateTimeOffset? expiresAtUtc)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE notices SET section_id = @section, content_blob = @blob, important = @important, expires_at_utc = @expires, updated_at_utc = @now WHERE id = @id";
        command.Parameters.AddWithValue("@section", sectionId is { } s ? s.ToString() : (object)DBNull.Value);
        command.Parameters.AddWithValue("@blob", contentBlob);
        command.Parameters.AddWithValue("@important", important ? 1 : 0);
        command.Parameters.AddWithValue("@expires", expiresAtUtc is { } e ? Format(e) : (object)DBNull.Value);
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    public bool DeleteNotice(Guid id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM notices WHERE id = @id";
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    private static AnnouncementRecord ReadAnnouncement(SqliteDataReader reader) =>
        new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
            DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
            reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture));

    /// <summary>Writes the device's own app/diagnostic logs to <c>archive/deregistered/{id}-{time}.json</c> (nothing when it has none).</summary>
    private void ArchiveDeviceLogs(SqliteConnection connection, Guid deviceId)
    {
        var archive = new Dictionary<string, List<Dictionary<string, object?>>>();
        foreach (var table in new[] { "device_app_logs", "diagnostic_logs" })
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} WHERE device_id = @id";
            command.Parameters.AddWithValue("@id", deviceId.ToString());
            using var reader = command.ExecuteReader();
            var rows = new List<Dictionary<string, object?>>();
            while (reader.Read())
            {
                var row = new Dictionary<string, object?>();
                for (var i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            if (rows.Count > 0)
                archive[table] = rows;
        }
        if (archive.Count == 0)
            return;

        Directory.CreateDirectory(_archiveDirectory);
        var path = Path.Combine(_archiveDirectory, $"{deviceId:N}-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(archive));
    }

    public (Guid DeviceId, string Secret, string RecoveryToken) CreateDevice(string displayName)
    {
        var deviceId = Guid.NewGuid();
        var secretBytes = RandomNumberGenerator.GetBytes(32);
        var secret = Convert.ToBase64String(secretBytes);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = HashSecret(secret, salt);

        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO devices (id, secret_salt, secret_hash, display_name, created_at_utc) VALUES (@id, @salt, @hash, @name, @created)",
            ("@id", deviceId.ToString()), ("@salt", salt), ("@hash", hash), ("@name", displayName), ("@created", Format(DateTimeOffset.UtcNow)));

        var recoveryToken = MintRecoveryToken(connection, displayName, deviceId);

        return (deviceId, secret, recoveryToken);
    }

    /// <summary>Mints a recovery token for an already-registered device (POST /me/recovery-token) — for devices created before tokens existed.</summary>
    public string IssueRecoveryToken(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT display_name FROM devices WHERE id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        var displayName = command.ExecuteScalar() as string ?? "Unknown";
        return MintRecoveryToken(connection, displayName, deviceId);
    }

    /// <summary>Inserts a fresh recovery token row (see device_recovery_tokens' own schema remarks) and returns the RAW token — never stored raw itself, only its hash. <paramref name="deviceId"/> (2026-11-18) lets <see cref="DeregisterDevice"/> revoke it.</summary>
    private static string MintRecoveryToken(SqliteConnection connection, string displayName, Guid deviceId)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var tokenHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        Execute(connection,
            "INSERT INTO device_recovery_tokens (token_hash, display_name, created_at_utc, device_id) VALUES (@hash, @name, @created, @device)",
            ("@hash", tokenHash), ("@name", displayName), ("@created", Format(DateTimeOffset.UtcNow)), ("@device", deviceId.ToString()));
        return token;
    }

    /// <summary>
    /// Validates and atomically consumes a device recovery token (one-time use, same shape as
    /// TryConsumeInvite) — the real gate /self-register now needs now that "reachable on the
    /// VPN/LAN" can no longer stand in for a credential. False for a missing/already-used/foreign token.
    /// </summary>
    public bool TryConsumeRecoveryToken(string token)
    {
        var tokenHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM device_recovery_tokens WHERE token_hash = @hash";
        command.Parameters.AddWithValue("@hash", tokenHash);
        return command.ExecuteNonQuery() > 0;
    }

    public bool TryAuthenticate(Guid deviceId, string secret)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT secret_salt, secret_hash FROM devices WHERE id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return false;

        var salt = (byte[])reader["secret_salt"];
        var storedHash = (byte[])reader["secret_hash"];
        var computedHash = HashSecret(secret, salt);

        return CryptographicOperations.FixedTimeEquals(computedHash, storedHash);
    }

    public void EnqueueOutbox(Guid recipientDeviceId, string frameJson)
    {
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO outbox (id, recipient_device_id, frame_json, created_at_utc) VALUES (@id, @recipient, @json, @created)",
            ("@id", Guid.NewGuid().ToString()), ("@recipient", recipientDeviceId.ToString()), ("@json", frameJson), ("@created", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>
    /// A new pairing invite replaces the ones the same sender already has queued for the same recipient
    /// (2026-10-23). Each invite closes whatever session the previous one created, so only the newest is
    /// ever useful — but a recipient that was offline collected one per hourly resync (11 seen live) and
    /// on reconnect accepted all of them, ending on a session that no longer matched the sender's newest.
    /// Only the invites queued AFTER the sender's last queued message are dropped: an invite followed by
    /// messages encrypted for the session it creates must stay, or those messages could never decrypt.
    /// </summary>
    public void SupersedeQueuedPairingFrames(Guid recipientDeviceId, Guid senderDeviceId)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            DELETE FROM outbox
            WHERE recipient_device_id = @recipient
              AND json_extract(frame_json, '$.Type') = 'pairing-deliver'
              AND json_extract(frame_json, '$.SenderDeviceId') = @sender
              AND created_at_utc > COALESCE(
                    (SELECT MAX(created_at_utc) FROM outbox
                     WHERE recipient_device_id = @recipient
                       AND json_extract(frame_json, '$.Type') = 'deliver'
                       AND json_extract(frame_json, '$.SenderDeviceId') = @sender), '')
            """,
            ("@recipient", recipientDeviceId.ToString()), ("@sender", senderDeviceId.ToString()));
    }

    /// <summary>Whether this device id is registered. A frame for an id that is not (a reinstalled/deregistered device whose old id a peer still has on file) can never be delivered, so queueing it only collects garbage.</summary>
    public bool DeviceExists(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM devices WHERE id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Removes queued frames whose recipient is no longer registered (see <see cref="DeviceExists"/>). Returns how many.</summary>
    public int PruneOutboxForUnknownDevices()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM outbox WHERE recipient_device_id NOT IN (SELECT id FROM devices)";
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// Every queued frame for a device, oldest first — called once right after it authenticates.
    /// Does NOT delete: the caller removes each row with <see cref="DeleteOutboxFrame"/> only after
    /// that frame was actually sent (2026-10-22 fix — it used to delete the whole batch up front, so a
    /// connection dropping mid-flush permanently lost every frame not yet sent).
    /// </summary>
    public IReadOnlyList<(string Id, string FrameJson)> PeekOutbox(Guid recipientDeviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, frame_json FROM outbox WHERE recipient_device_id = @recipient ORDER BY created_at_utc";
        command.Parameters.AddWithValue("@recipient", recipientDeviceId.ToString());

        var frames = new List<(string, string)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            frames.Add(((string)reader["id"], (string)reader["frame_json"]));
        return frames;
    }

    public void DeleteOutboxFrame(string id)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM outbox WHERE id = @id", ("@id", id));
    }

    public LibraryFileRecord InsertLibraryFileMetadata(string folderPath, string fileName, IReadOnlyList<string> tags, long sizeBytes, string contentHash, Guid uploadedByDeviceId, bool listed = true)
    {
        var id = Guid.NewGuid();
        var uploadedAtUtc = DateTimeOffset.UtcNow;
        var tagsJson = JsonSerializer.Serialize(tags);

        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO library_files (id, folder_path, file_name, tags_json, size_bytes, content_hash, uploaded_by_device_id, uploaded_at_utc, is_listed) VALUES (@id, @folder, @name, @tags, @size, @hash, @uploader, @created, @listed)",
            ("@id", id.ToString()), ("@folder", folderPath), ("@name", fileName), ("@tags", tagsJson),
            ("@size", sizeBytes), ("@hash", contentHash), ("@uploader", uploadedByDeviceId.ToString()), ("@created", Format(uploadedAtUtc)), ("@listed", listed ? 1 : 0));

        return new LibraryFileRecord(id, folderPath, fileName, tags, sizeBytes, uploadedByDeviceId, uploadedAtUtc);
    }

    /// <summary>Metadata-only search — every filter is optional (an omitted one is not applied); <paramref name="query"/> matches against the file name.</summary>
    public IReadOnlyList<LibraryFileRecord> SearchLibraryFiles(string? query, string? folderPath, string? tag)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();

        // Only real community-library files are browsable — private chat attachments (is_listed = 0)
        // are reachable only by id via GetLibraryFile, never listed here (2026-09-14).
        var whereParts = new List<string> { "is_listed = 1" };
        if (!string.IsNullOrWhiteSpace(query))
        {
            whereParts.Add("file_name LIKE @query");
            command.Parameters.AddWithValue("@query", $"%{query}%");
        }
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            whereParts.Add("folder_path LIKE @folder");
            command.Parameters.AddWithValue("@folder", $"%{folderPath}%");
        }
        if (!string.IsNullOrWhiteSpace(tag))
        {
            // Tags are stored as a JSON string array; matching the quoted form avoids a
            // substring of one tag accidentally matching a different, longer tag.
            whereParts.Add("tags_json LIKE @tag");
            command.Parameters.AddWithValue("@tag", $"%\"{tag}\"%");
        }

        command.CommandText = "SELECT id, folder_path, file_name, tags_json, size_bytes, uploaded_by_device_id, uploaded_at_utc FROM library_files"
            + (whereParts.Count > 0 ? " WHERE " + string.Join(" AND ", whereParts) : "")
            + " ORDER BY uploaded_at_utc DESC";

        var results = new List<LibraryFileRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add(ReadLibraryFileRecord(reader));

        return results;
    }

    public LibraryFileRecord? GetLibraryFile(Guid id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, folder_path, file_name, tags_json, size_bytes, uploaded_by_device_id, uploaded_at_utc FROM library_files WHERE id = @id";
        command.Parameters.AddWithValue("@id", id.ToString());

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadLibraryFileRecord(reader) : null;
    }

    /// <summary>
    /// Promotes a private chat attachment to the community library (2026-09-14, 2.3 "move from local
    /// archive to global") — flips is_listed to 1 so it becomes browsable, optionally moving it into a
    /// folder. Returns false (no-op) unless the caller is the original uploader or
    /// <paramref name="isAdminOverride"/> is set (the same cooperative-role trust as delete). Already-
    /// listed files are unaffected (idempotent).
    /// </summary>
    public bool TryPublishLibraryFile(Guid id, Guid callerDeviceId, bool isAdminOverride, string? folderPath)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        var setFolder = string.IsNullOrWhiteSpace(folderPath) ? "" : ", folder_path = @folder";
        command.CommandText = isAdminOverride
            ? $"UPDATE library_files SET is_listed = 1{setFolder} WHERE id = @id"
            : $"UPDATE library_files SET is_listed = 1{setFolder} WHERE id = @id AND uploaded_by_device_id = @caller";
        command.Parameters.AddWithValue("@id", id.ToString());
        if (!isAdminOverride)
            command.Parameters.AddWithValue("@caller", callerDeviceId.ToString());
        if (!string.IsNullOrWhiteSpace(folderPath))
            command.Parameters.AddWithValue("@folder", folderPath);

        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Deletes metadata only — the caller is responsible for also removing the on-disk blob (see <see cref="GetLibraryFilePath"/>). Deletes nothing (returns false) unless the caller is the original uploader or <paramref name="isAdminOverride"/> is set.</summary>
    public bool TryDeleteLibraryFile(Guid id, Guid callerDeviceId, bool isAdminOverride)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = isAdminOverride
            ? "DELETE FROM library_files WHERE id = @id"
            : "DELETE FROM library_files WHERE id = @id AND uploaded_by_device_id = @caller";
        command.Parameters.AddWithValue("@id", id.ToString());
        if (!isAdminOverride)
            command.Parameters.AddWithValue("@caller", callerDeviceId.ToString());

        return command.ExecuteNonQuery() > 0;
    }

    // --- Library sub-categories + links (2026-10-02) — see library_subcategories/library_links'
    // schema remarks above.

    public LibrarySubcategoryRecord CreateLibrarySubcategory(string parentCategory, string name, Guid createdByDeviceId)
    {
        using var connection = OpenConnection();
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        Execute(connection,
            "INSERT INTO library_subcategories (id, parent_category, name, created_by_device_id, created_at_utc) VALUES (@id, @parent, @name, @creator, @now)",
            ("@id", id.ToString()), ("@parent", parentCategory), ("@name", name), ("@creator", createdByDeviceId.ToString()), ("@now", Format(now)));
        return new LibrarySubcategoryRecord(id, parentCategory, name, createdByDeviceId, now);
    }

    public IReadOnlyList<LibrarySubcategoryRecord> GetLibrarySubcategories(string parentCategory)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, parent_category, name, created_by_device_id, created_at_utc FROM library_subcategories WHERE parent_category = @parent ORDER BY name COLLATE NOCASE";
        command.Parameters.AddWithValue("@parent", parentCategory);

        var results = new List<LibrarySubcategoryRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new LibrarySubcategoryRecord(
                Guid.Parse((string)reader["id"]),
                (string)reader["parent_category"],
                (string)reader["name"],
                Guid.Parse((string)reader["created_by_device_id"]),
                DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture)));
        }
        return results;
    }

    public LibrarySubcategoryRecord? GetLibrarySubcategory(Guid id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, parent_category, name, created_by_device_id, created_at_utc FROM library_subcategories WHERE id = @id";
        command.Parameters.AddWithValue("@id", id.ToString());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return new LibrarySubcategoryRecord(
            Guid.Parse((string)reader["id"]),
            (string)reader["parent_category"],
            (string)reader["name"],
            Guid.Parse((string)reader["created_by_device_id"]),
            DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// 2026-11-18: whether a library branch still holds anything — a listed file filed in it or deeper, a sub-category
    /// under it, or a link of its own. A branch is only deleted empty, so nothing ever becomes unreachable.
    /// </summary>
    public bool IsLibraryBranchInUse(Guid subcategoryId, string folderPath)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        // substr instead of LIKE: a name may contain '_' or '%'.
        command.CommandText = """
            SELECT
              EXISTS(SELECT 1 FROM library_files WHERE is_listed = 1
                     AND (folder_path = @path OR substr(folder_path, 1, length(@path) + 1) = @path || '/'))
              OR EXISTS(SELECT 1 FROM library_subcategories
                        WHERE parent_category = @path OR substr(parent_category, 1, length(@path) + 1) = @path || '/')
              OR EXISTS(SELECT 1 FROM library_links WHERE subcategory_id = @id)
            """;
        command.Parameters.AddWithValue("@path", folderPath);
        command.Parameters.AddWithValue("@id", subcategoryId.ToString());
        return Convert.ToInt64(command.ExecuteScalar()) != 0;
    }

    /// <summary>
    /// 2026-11-18 ("přesouvat výukové materiály"): files a listed library file under another folder, and the teaching
    /// document whose current version it is along with it. False when there is no such listed file.
    /// </summary>
    public bool MoveLibraryFile(Guid id, string folderPath)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE library_files SET folder_path = @folder WHERE id = @id AND is_listed = 1";
        command.Parameters.AddWithValue("@folder", folderPath);
        command.Parameters.AddWithValue("@id", id.ToString());
        if (command.ExecuteNonQuery() == 0)
            return false;
        Execute(connection, transaction, "UPDATE library_documents SET folder_path = @folder WHERE current_library_file_id = @id",
            ("@folder", folderPath), ("@id", id.ToString()));
        transaction.Commit();
        return true;
    }

    /// <summary>Deletes nothing (returns false) unless the caller created it or <paramref name="isAdminOverride"/> is set — same cooperative-role trust as <see cref="TryDeleteLibraryFile"/>. Does not touch any files/links already filed under it — callers check <see cref="IsLibraryBranchInUse"/> first (2026-11-18), so only an empty branch goes.</summary>
    public bool TryDeleteLibrarySubcategory(Guid id, Guid callerDeviceId, bool isAdminOverride)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = isAdminOverride
            ? "DELETE FROM library_subcategories WHERE id = @id"
            : "DELETE FROM library_subcategories WHERE id = @id AND created_by_device_id = @caller";
        command.Parameters.AddWithValue("@id", id.ToString());
        if (!isAdminOverride)
            command.Parameters.AddWithValue("@caller", callerDeviceId.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    public LibraryLinkRecord CreateLibraryLink(Guid subcategoryId, string title, string url, Guid createdByDeviceId)
    {
        using var connection = OpenConnection();
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        Execute(connection,
            "INSERT INTO library_links (id, subcategory_id, title, url, created_by_device_id, created_at_utc) VALUES (@id, @sub, @title, @url, @creator, @now)",
            ("@id", id.ToString()), ("@sub", subcategoryId.ToString()), ("@title", title), ("@url", url), ("@creator", createdByDeviceId.ToString()), ("@now", Format(now)));
        return new LibraryLinkRecord(id, subcategoryId, title, url, createdByDeviceId, now);
    }

    public IReadOnlyList<LibraryLinkRecord> GetLibraryLinks(Guid subcategoryId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, subcategory_id, title, url, created_by_device_id, created_at_utc FROM library_links WHERE subcategory_id = @sub ORDER BY created_at_utc";
        command.Parameters.AddWithValue("@sub", subcategoryId.ToString());

        var results = new List<LibraryLinkRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new LibraryLinkRecord(
                Guid.Parse((string)reader["id"]),
                Guid.Parse((string)reader["subcategory_id"]),
                (string)reader["title"],
                (string)reader["url"],
                Guid.Parse((string)reader["created_by_device_id"]),
                DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture)));
        }
        return results;
    }

    public bool TryDeleteLibraryLink(Guid id, Guid callerDeviceId, bool isAdminOverride)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = isAdminOverride
            ? "DELETE FROM library_links WHERE id = @id"
            : "DELETE FROM library_links WHERE id = @id AND created_by_device_id = @caller";
        command.Parameters.AddWithValue("@id", id.ToString());
        if (!isAdminOverride)
            command.Parameters.AddWithValue("@caller", callerDeviceId.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    // --- Document Library content-approval workflow (2026-10-01) — see library_documents/
    // library_document_versions/library_document_reviews's own schema remarks above. "The latest
    // version" (whatever is currently Draft/PendingReview) is always the version row with the highest
    // version_number for a document — there is deliberately no separate "pending version" column,
    // since only one version is ever in flight at a time (ReviewAsync only acts once a document is
    // PendingReview, and SubmitLibraryDocumentForReview requires Draft first).

    public LibraryDocumentRecord CreateLibraryDocument(string title, string folderPath, Guid libraryFileId, Guid createdByDeviceId, string? changeNote, Guid? documentId = null)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        // CMS documents (2026-10-18) pick their own id so the library document id equals CmsDocument.DocumentId.
        var id = documentId ?? Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        Execute(connection, transaction,
            """
            INSERT INTO library_documents (id, title, folder_path, status, current_version_id, current_library_file_id, created_by_device_id, submitted_by_device_id, submitted_at_utc, created_at_utc, updated_at_utc)
            VALUES (@id, @title, @folder, 'Draft', NULL, NULL, @creator, NULL, NULL, @now, @now)
            """,
            ("@id", id.ToString()), ("@title", title), ("@folder", folderPath), ("@creator", createdByDeviceId.ToString()), ("@now", Format(now)));

        InsertNextVersion(connection, transaction, id, libraryFileId, createdByDeviceId, changeNote, now);

        transaction.Commit();
        return new LibraryDocumentRecord(id, title, folderPath, "Draft", null, null, createdByDeviceId, null, null, now, now);
    }

    /// <summary>Gives <paramref name="editorDeviceId"/> editing rights on the CMS document. Idempotent: an already active grant is returned unchanged.</summary>
    public CmsEditorGrantRecord GrantCmsEditor(Guid documentId, Guid editorDeviceId, string title, string folderPath, Guid grantedBy)
    {
        using var connection = OpenConnection();
        var email = GetMemberEmail(connection, editorDeviceId);
        var (filter, filterParams) = MemberFilter(editorDeviceId, email);
        var where = $"WHERE e.document_id = @doc AND e.ended_at_utc IS NULL AND {filter}";
        var parameters = filterParams.Append(("@doc", (object)documentId.ToString())).ToArray();

        var existing = QueryCmsGrants(connection, where, parameters).FirstOrDefault();
        if (existing is not null)
            return existing;

        Execute(connection,
            "INSERT INTO cms_document_editors (document_id, editor_device_id, editor_email, title, folder_path, granted_by, granted_at_utc) VALUES (@doc, @editor, @email, @title, @folder, @by, @now)",
            ("@doc", documentId.ToString()), ("@editor", editorDeviceId.ToString()), ("@email", (object?)email ?? DBNull.Value),
            ("@title", title), ("@folder", folderPath), ("@by", grantedBy.ToString()), ("@now", Format(DateTimeOffset.UtcNow)));
        return QueryCmsGrants(connection, where, parameters).First();
    }

    /// <summary>
    /// The member identity of a device: the e-mail it was activated with (the member declares it at
    /// installation), falling back to the e-mail of the ARIM contact the device is linked to. Lower-cased;
    /// null when the relay knows neither.
    /// </summary>
    public string? GetMemberEmail(Guid deviceId)
    {
        using var connection = OpenConnection();
        return GetMemberEmail(connection, deviceId);
    }

    private static string? GetMemberEmail(SqliteConnection connection, Guid deviceId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT LOWER(TRIM(COALESCE(
                (SELECT NULLIF(TRIM(a.email), '') FROM activation_requests a WHERE a.assigned_device_id = @id AND a.status = 'Approved' ORDER BY a.created_at_utc DESC LIMIT 1),
                (SELECT NULLIF(TRIM(sc.email), '') FROM directory_entries e JOIN shared_contacts sc ON sc.id = e.arim_contact_id WHERE e.device_id = @id))))
            """;
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        return command.ExecuteScalar() as string;
    }

    /// <summary>Editing is PC-only (the editor exists nowhere else); the platform is what the device reports to the directory.</summary>
    public bool IsPcDevice(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT platform FROM directory_entries WHERE device_id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        return command.ExecuteScalar() is string platform &&
               (platform.Equals("WinUI", StringComparison.OrdinalIgnoreCase) || platform.Equals("Windows", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>SQL matching the grants that belong to the same member as <paramref name="deviceId"/>: same e-mail, or (no e-mail known) the same device.</summary>
    private static (string Sql, (string Name, object Value)[] Parameters) MemberFilter(Guid deviceId, string? email) =>
        ("(e.editor_device_id = @dev OR (@email IS NOT NULL AND e.editor_email = @email))",
         [("@dev", deviceId.ToString()), ("@email", (object?)email ?? DBNull.Value)]);

    /// <summary>Member key used for annotation visibility: the e-mail identity, or "dev:&lt;deviceId&gt;" when none is known.</summary>
    public string GetMemberKey(Guid deviceId) => GetMemberEmail(deviceId) ?? $"dev:{deviceId}";

    public CmsAnnotationRecord CreateCmsAnnotation(Guid id, Guid documentId, Guid authorDeviceId, string audience, IReadOnlyCollection<Guid> recipientDeviceIds, string bodyBlob)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var authorKey = GetMemberKey(authorDeviceId);
        var now = Format(DateTimeOffset.UtcNow);

        Execute(connection, transaction,
            "INSERT INTO cms_annotations (id, document_id, author_device_id, author_key, audience, body_blob, created_at_utc, updated_at_utc) VALUES (@id, @doc, @author, @key, @aud, @blob, @now, @now)",
            ("@id", id.ToString()), ("@doc", documentId.ToString()), ("@author", authorDeviceId.ToString()), ("@key", authorKey),
            ("@aud", audience), ("@blob", bodyBlob), ("@now", now));
        if (audience == "selected")
        {
            foreach (var key in recipientDeviceIds.Select(GetMemberKey).Distinct())
                Execute(connection, transaction, "INSERT OR IGNORE INTO cms_annotation_recipients (annotation_id, member_key) VALUES (@id, @key)", ("@id", id.ToString()), ("@key", key));
        }
        transaction.Commit();
        return GetCmsAnnotation(id, authorDeviceId)!;
    }

    /// <summary>One annotation as seen by <paramref name="viewerDeviceId"/>, or null when it doesn't exist or isn't visible to them.</summary>
    public CmsAnnotationRecord? GetCmsAnnotation(Guid id, Guid viewerDeviceId) =>
        QueryCmsAnnotations("a.id = @id", [("@id", id.ToString())], viewerDeviceId).FirstOrDefault();

    public IReadOnlyList<CmsAnnotationRecord> GetCmsAnnotations(Guid documentId, Guid viewerDeviceId) =>
        QueryCmsAnnotations("a.document_id = @doc", [("@doc", documentId.ToString())], viewerDeviceId);

    private List<CmsAnnotationRecord> QueryCmsAnnotations(string where, (string Name, object Value)[] parameters, Guid viewerDeviceId)
    {
        var viewerKey = GetMemberKey(viewerDeviceId);
        var isAdmin = GetDevicePolicy(viewerDeviceId)?.Role == 0;
        var isModifier = GetDevicePolicy(viewerDeviceId)?.Role == 1;

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT a.id, a.document_id, a.author_device_id, a.author_key, a.audience, a.body_blob, a.moderation, a.created_at_utc, a.updated_at_utc,
                   a.incorporated_in_version_id,
                   EXISTS (SELECT 1 FROM cms_annotation_hides h WHERE h.annotation_id = a.id AND h.member_key = @viewer) AS hidden,
                   EXISTS (SELECT 1 FROM cms_annotation_recipients r WHERE r.annotation_id = a.id AND r.member_key = @viewer) AS is_recipient,
                   COALESCE(e.display_name, d.display_name, 'Neznámý') AS author_name
            FROM cms_annotations a
            LEFT JOIN directory_entries e ON e.device_id = a.author_device_id
            LEFT JOIN devices d ON d.id = a.author_device_id
            WHERE a.deleted_at_utc IS NULL AND {where}
            ORDER BY a.created_at_utc
            """;
        command.Parameters.AddWithValue("@viewer", viewerKey);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);

        var list = new List<CmsAnnotationRecord>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var audience = (string)reader["audience"];
                var mine = (string)reader["author_key"] == viewerKey;
                var documentId = Guid.Parse((string)reader["document_id"]);
                // Moderators: Admin or Modifier only. An editor with an active grant may edit the
                // document but not approve/decline/incorporate proposals on it (user's decision).
                var canModerate = isAdmin || isModifier;
                var moderation = (string)reader["moderation"];
                // A proposal is addressed to the moderators, whatever its audience was.
                var visible = isAdmin || mine || audience == "all" || (audience == "selected" && Convert.ToInt32(reader["is_recipient"]) != 0)
                              || (moderation == "pending" && canModerate);
                if (!visible) continue;

                list.Add(new CmsAnnotationRecord(
                    Guid.Parse((string)reader["id"]), documentId, Guid.Parse((string)reader["author_device_id"]),
                    (string)reader["author_name"], audience, (string)reader["body_blob"], moderation,
                    DateTimeOffset.Parse((string)reader["created_at_utc"]), DateTimeOffset.Parse((string)reader["updated_at_utc"]),
                    Convert.ToInt32(reader["hidden"]) != 0, mine, [], canModerate,
                    reader["incorporated_in_version_id"] as string));
            }
        }

        // Replies for the visible annotations only.
        foreach (var annotation in list)
        {
            using var replyCommand = connection.CreateCommand();
            replyCommand.CommandText = """
                SELECT r.id, r.author_device_id, r.body_blob, r.created_at_utc, COALESCE(e.display_name, d.display_name, 'Neznámý') AS author_name
                FROM cms_annotation_replies r
                LEFT JOIN directory_entries e ON e.device_id = r.author_device_id
                LEFT JOIN devices d ON d.id = r.author_device_id
                WHERE r.annotation_id = @id ORDER BY r.created_at_utc
                """;
            replyCommand.Parameters.AddWithValue("@id", annotation.Id.ToString());
            using var replyReader = replyCommand.ExecuteReader();
            while (replyReader.Read())
            {
                annotation.Replies.Add(new CmsAnnotationReplyRecord(
                    Guid.Parse((string)replyReader["id"]), Guid.Parse((string)replyReader["author_device_id"]),
                    (string)replyReader["author_name"], (string)replyReader["body_blob"], DateTimeOffset.Parse((string)replyReader["created_at_utc"])));
            }
        }
        return list;
    }

    /// <summary>Appends a reply. Returns null when the annotation doesn't exist or isn't visible to the replier.</summary>
    public CmsAnnotationRecord? AddCmsAnnotationReply(Guid annotationId, Guid authorDeviceId, string bodyBlob)
    {
        if (GetCmsAnnotation(annotationId, authorDeviceId) is null) return null;
        using var connection = OpenConnection();
        var now = Format(DateTimeOffset.UtcNow);
        Execute(connection, "INSERT INTO cms_annotation_replies (id, annotation_id, author_device_id, body_blob, created_at_utc) VALUES (@id, @ann, @author, @blob, @now)",
            ("@id", Guid.NewGuid().ToString()), ("@ann", annotationId.ToString()), ("@author", authorDeviceId.ToString()), ("@blob", bodyBlob), ("@now", now));
        Execute(connection, "UPDATE cms_annotations SET updated_at_utc = @now WHERE id = @id", ("@id", annotationId.ToString()), ("@now", now));
        return GetCmsAnnotation(annotationId, authorDeviceId);
    }

    /// <summary>Soft-deletes an annotation. Allowed for its author (same member) and for Admin/Modifier (same moderation right as incorporate/decline/keep); returns false otherwise.</summary>
    public bool DeleteCmsAnnotation(Guid annotationId, Guid deviceId)
    {
        var annotation = GetCmsAnnotation(annotationId, deviceId);
        var policy = GetDevicePolicy(deviceId);
        var canModerate = policy?.Role is 0 or 1;
        if (annotation is null || (!annotation.IsMine && !canModerate)) return false;

        using var connection = OpenConnection();
        var now = Format(DateTimeOffset.UtcNow);
        Execute(connection, "UPDATE cms_annotations SET deleted_at_utc = @now, updated_at_utc = @now WHERE id = @id", ("@id", annotationId.ToString()), ("@now", now));
        return true;
    }

    /// <summary>The author proposes the annotation for incorporation into the document. Only its author may; returns null otherwise or when it isn't proposable.</summary>
    public CmsAnnotationRecord? ProposeCmsAnnotation(Guid annotationId, Guid deviceId, string? note)
    {
        var annotation = GetCmsAnnotation(annotationId, deviceId);
        if (annotation is null || !annotation.IsMine || annotation.Moderation is "pending" or "incorporated") return null;
        SetModeration(annotationId, deviceId, "pending", "proposed", note);
        return GetCmsAnnotation(annotationId, deviceId);
    }

    /// <summary>
    /// A moderator's decision on a pending proposal: <c>incorporated</c> (the editor has put it into the
    /// document), <c>declined</c>, or <c>kept</c> (stays as a comment visible to everyone). Null when the
    /// caller may not moderate this document or the annotation isn't pending.
    /// </summary>
    public CmsAnnotationRecord? ModerateCmsAnnotation(Guid annotationId, Guid moderatorDeviceId, string decision, string? note, string? incorporatedInVersionId = null)
    {
        var annotation = GetCmsAnnotation(annotationId, moderatorDeviceId);
        if (annotation is null || !annotation.CanModerate || annotation.Moderation != "pending") return null;
        // Same rule as document review: nobody but Admin decides on their own proposal.
        if (annotation.IsMine && GetDevicePolicy(moderatorDeviceId)?.Role != 0) return null;

        using (var connection = OpenConnection())
        {
            if (decision == "kept")
                Execute(connection, "UPDATE cms_annotations SET audience = 'all' WHERE id = @id", ("@id", annotationId.ToString()));
            if (decision == "incorporated" && incorporatedInVersionId is not null)
                Execute(connection, "UPDATE cms_annotations SET incorporated_in_version_id = @v WHERE id = @id",
                    ("@id", annotationId.ToString()), ("@v", incorporatedInVersionId));
        }
        SetModeration(annotationId, moderatorDeviceId, decision, decision, note);
        return GetCmsAnnotation(annotationId, moderatorDeviceId);
    }

    /// <summary>All pending proposals across every document, for the shared moderation queue (caller must already be checked as Admin/Modifier).</summary>
    public IReadOnlyList<CmsPendingAnnotationRecord> GetPendingCmsAnnotations()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.id, a.document_id, COALESCE(ld.title, 'Neznámý dokument') AS document_title,
                   COALESCE(e.display_name, d.display_name, 'Neznámý') AS author_name, a.body_blob, a.created_at_utc
            FROM cms_annotations a
            LEFT JOIN library_documents ld ON ld.id = a.document_id
            LEFT JOIN directory_entries e ON e.device_id = a.author_device_id
            LEFT JOIN devices d ON d.id = a.author_device_id
            WHERE a.deleted_at_utc IS NULL AND a.moderation = 'pending'
            ORDER BY a.created_at_utc
            """;
        var list = new List<CmsPendingAnnotationRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new CmsPendingAnnotationRecord(
                Guid.Parse((string)reader["id"]), Guid.Parse((string)reader["document_id"]), (string)reader["document_title"],
                (string)reader["author_name"], (string)reader["body_blob"], DateTimeOffset.Parse((string)reader["created_at_utc"])));
        }
        return list;
    }

    /// <summary>The caller's own annotations that have been proposed or decided — used by the author's device to notice a moderation decision happened.</summary>
    public IReadOnlyList<CmsMyAnnotationRecord> GetMyCmsAnnotations(Guid deviceId)
    {
        var myKey = GetMemberKey(deviceId);
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.id, COALESCE(ld.title, 'Neznámý dokument') AS document_title, a.moderation, a.updated_at_utc
            FROM cms_annotations a
            LEFT JOIN library_documents ld ON ld.id = a.document_id
            WHERE a.deleted_at_utc IS NULL AND a.author_key = @key AND a.moderation != 'none'
            ORDER BY a.updated_at_utc DESC
            LIMIT 200
            """;
        command.Parameters.AddWithValue("@key", myKey);
        var list = new List<CmsMyAnnotationRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new CmsMyAnnotationRecord(
                Guid.Parse((string)reader["id"]), (string)reader["document_title"], (string)reader["moderation"],
                DateTimeOffset.Parse((string)reader["updated_at_utc"])));
        }
        return list;
    }

    private void SetModeration(Guid annotationId, Guid actorDeviceId, string state, string action, string? note)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var now = Format(DateTimeOffset.UtcNow);
        Execute(connection, transaction, "UPDATE cms_annotations SET moderation = @state, updated_at_utc = @now WHERE id = @id",
            ("@id", annotationId.ToString()), ("@state", state), ("@now", now));
        Execute(connection, transaction, "INSERT INTO cms_annotation_events (id, annotation_id, actor_device_id, action, note, at_utc) VALUES (@e, @id, @actor, @action, @note, @now)",
            ("@e", Guid.NewGuid().ToString()), ("@id", annotationId.ToString()), ("@actor", actorDeviceId.ToString()), ("@action", action),
            ("@note", (object?)note ?? DBNull.Value), ("@now", now));
        transaction.Commit();
    }

    /// <summary>Per-member "ignore": hides (or un-hides) an annotation for this member only. Returns false when it isn't visible to them.</summary>
    public bool SetCmsAnnotationHidden(Guid annotationId, Guid deviceId, bool hidden)
    {
        if (GetCmsAnnotation(annotationId, deviceId) is null) return false;
        using var connection = OpenConnection();
        var key = GetMemberKey(deviceId);
        if (hidden)
            Execute(connection, "INSERT OR REPLACE INTO cms_annotation_hides (annotation_id, member_key, hidden_at_utc) VALUES (@id, @key, @now)",
                ("@id", annotationId.ToString()), ("@key", key), ("@now", Format(DateTimeOffset.UtcNow)));
        else
            Execute(connection, "DELETE FROM cms_annotation_hides WHERE annotation_id = @id AND member_key = @key", ("@id", annotationId.ToString()), ("@key", key));
        return true;
    }

    /// <summary>The members an assigner can hand a document to: one entry per e-mail (the oldest-seen device represents it), or per device when no e-mail is known.</summary>
    public IReadOnlyList<(Guid DeviceId, string DisplayName, string? Email)> GetCmsAssignableMembers()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM devices";
        var ids = new List<Guid>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                ids.Add(Guid.Parse((string)reader["id"]));

        var members = new List<(Guid, string, string?)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var email = GetMemberEmail(connection, id);
            if (email is not null && !seen.Add(email)) continue;
            members.Add((id, GetDeviceDisplayName(id), email));
        }
        return members.OrderBy(m => m.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Ends an active grant (reason "revoked"). Returns false when there was none.</summary>
    public bool RevokeCmsEditor(Guid documentId, Guid editorDeviceId)
    {
        using var connection = OpenConnection();
        var (filter, filterParams) = MemberFilter(editorDeviceId, GetMemberEmail(connection, editorDeviceId));
        using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE cms_document_editors AS e SET ended_at_utc = @now, end_reason = 'revoked' WHERE e.document_id = @doc AND e.ended_at_utc IS NULL AND {filter}";
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@doc", documentId.ToString());
        foreach (var (name, value) in filterParams)
            command.Parameters.AddWithValue(name, value);
        return command.ExecuteNonQuery() > 0;
    }

    public string GetDeviceDisplayName(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(e.display_name, d.display_name, 'Neznámý')
            FROM (SELECT @id AS id) x
            LEFT JOIN directory_entries e ON e.device_id = x.id
            LEFT JOIN devices d ON d.id = x.id
            """;
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        return command.ExecuteScalar() as string ?? "Neznámý";
    }

    public bool HasActiveCmsGrant(Guid documentId, Guid deviceId)
    {
        using var connection = OpenConnection();
        var (filter, filterParams) = MemberFilter(deviceId, GetMemberEmail(connection, deviceId));
        return QueryCmsGrants(connection, $"WHERE e.document_id = @doc AND e.ended_at_utc IS NULL AND {filter}",
            filterParams.Append(("@doc", (object)documentId.ToString())).ToArray()).Count > 0;
    }

    /// <summary>Active grants: one editor's own ("Moje zadání") or, with <c>null</c>, everyone's (assigner overview).</summary>
    public IReadOnlyList<CmsEditorGrantRecord> GetActiveCmsGrants(Guid? editorDeviceId)
    {
        using var connection = OpenConnection();
        if (editorDeviceId is not { } id)
            return QueryCmsGrants(connection, "WHERE e.ended_at_utc IS NULL");

        var (filter, filterParams) = MemberFilter(id, GetMemberEmail(connection, id));
        return QueryCmsGrants(connection, $"WHERE e.ended_at_utc IS NULL AND {filter}", filterParams);
    }

    private static List<CmsEditorGrantRecord> QueryCmsGrants(SqliteConnection connection, string where, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT e.document_id, e.editor_device_id, e.title, e.folder_path, e.granted_by, e.granted_at_utc, d.status
            FROM cms_document_editors e LEFT JOIN library_documents d ON d.id = e.document_id
            {where} ORDER BY e.granted_at_utc DESC
            """;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);

        var list = new List<CmsEditorGrantRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new CmsEditorGrantRecord(
                Guid.Parse((string)reader["document_id"]), Guid.Parse((string)reader["editor_device_id"]),
                (string)reader["title"], (string)reader["folder_path"], Guid.Parse((string)reader["granted_by"]),
                DateTimeOffset.Parse((string)reader["granted_at_utc"]), reader["status"] is DBNull ? null : (string)reader["status"]));
        }
        return list;
    }

    /// <summary>Stages a new version (e.g. revising a Rejected document) and resets status to Draft. Returns null if the document doesn't exist.</summary>
    public LibraryDocumentRecord? AddLibraryDocumentVersion(Guid documentId, Guid libraryFileId, Guid authorDeviceId, string? changeNote)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        if (GetLibraryDocument(connection, transaction, documentId) is null)
            return null;

        var now = DateTimeOffset.UtcNow;
        InsertNextVersion(connection, transaction, documentId, libraryFileId, authorDeviceId, changeNote, now);
        Execute(connection, transaction,
            "UPDATE library_documents SET status = 'Draft', submitted_by_device_id = NULL, submitted_at_utc = NULL, updated_at_utc = @now WHERE id = @id",
            ("@id", documentId.ToString()), ("@now", Format(now)));

        var result = GetLibraryDocument(connection, transaction, documentId);
        transaction.Commit();
        return result;
    }

    private static void InsertNextVersion(SqliteConnection connection, SqliteTransaction transaction, Guid documentId, Guid libraryFileId, Guid authorDeviceId, string? changeNote, DateTimeOffset now)
    {
        using var maxCommand = connection.CreateCommand();
        maxCommand.Transaction = transaction;
        maxCommand.CommandText = "SELECT COALESCE(MAX(version_number), 0) FROM library_document_versions WHERE library_document_id = @id";
        maxCommand.Parameters.AddWithValue("@id", documentId.ToString());
        var nextVersion = Convert.ToInt32(maxCommand.ExecuteScalar()) + 1;

        Execute(connection, transaction,
            """
            INSERT INTO library_document_versions (id, library_document_id, version_number, library_file_id, author_device_id, created_at_utc, change_note)
            VALUES (@id, @docId, @versionNumber, @fileId, @author, @now, @note)
            """,
            ("@id", Guid.NewGuid().ToString()), ("@docId", documentId.ToString()), ("@versionNumber", nextVersion),
            ("@fileId", libraryFileId.ToString()), ("@author", authorDeviceId.ToString()), ("@now", Format(now)), ("@note", (object?)changeNote ?? DBNull.Value));
    }

    /// <summary>Moves the document's current (Draft) version into the reviewer queue. Returns null if the document doesn't exist or isn't currently Draft.</summary>
    public LibraryDocumentRecord? SubmitLibraryDocumentForReview(Guid documentId, Guid submittedByDeviceId)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var existing = GetLibraryDocument(connection, transaction, documentId);
        if (existing is null || existing.Status != "Draft")
            return null;

        var now = DateTimeOffset.UtcNow;
        Execute(connection, transaction,
            "UPDATE library_documents SET status = 'PendingReview', submitted_by_device_id = @submitter, submitted_at_utc = @now, updated_at_utc = @now WHERE id = @id",
            ("@id", documentId.ToString()), ("@submitter", submittedByDeviceId.ToString()), ("@now", Format(now)));

        var result = GetLibraryDocument(connection, transaction, documentId);
        transaction.Commit();
        return result;
    }

    /// <summary>
    /// Approves (publishes) the document's current pending version: lists the new version's
    /// library_files row, unlists the PREVIOUS current one (if any — a first-ever version has none),
    /// and advances current_version_id/current_library_file_id. Records the decision in
    /// library_document_reviews. Returns null if the document doesn't exist or isn't PendingReview.
    /// </summary>
    /// <summary><paramref name="folderPath"/> (2026-11-18): files the approved document — and its now-listed library file — under that library folder; null keeps the current one.</summary>
    public LibraryDocumentRecord? ApproveLibraryDocumentVersion(Guid documentId, Guid reviewerDeviceId, string? comment, string? folderPath = null)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var existing = GetLibraryDocument(connection, transaction, documentId);
        if (existing is null || existing.Status != "PendingReview")
            return null;

        var latestVersion = GetLatestVersion(connection, transaction, documentId)
            ?? throw new InvalidOperationException($"library_documents row {documentId} has no versions — data integrity bug.");

        var now = DateTimeOffset.UtcNow;
        if (existing.CurrentLibraryFileId is { } previousFileId)
            Execute(connection, transaction, "UPDATE library_files SET is_listed = 0 WHERE id = @id", ("@id", previousFileId.ToString()));
        Execute(connection, transaction, "UPDATE library_files SET is_listed = 1 WHERE id = @id", ("@id", latestVersion.LibraryFileId.ToString()));

        Execute(connection, transaction,
            "UPDATE library_documents SET status = 'Published', current_version_id = @versionId, current_library_file_id = @fileId, updated_at_utc = @now WHERE id = @id",
            ("@id", documentId.ToString()), ("@versionId", latestVersion.Id.ToString()), ("@fileId", latestVersion.LibraryFileId.ToString()), ("@now", Format(now)));

        if (folderPath is not null)
        {
            Execute(connection, transaction, "UPDATE library_documents SET folder_path = @folder WHERE id = @id",
                ("@id", documentId.ToString()), ("@folder", folderPath));
            Execute(connection, transaction, "UPDATE library_files SET folder_path = @folder WHERE id = @id",
                ("@id", latestVersion.LibraryFileId.ToString()), ("@folder", folderPath));
        }

        InsertReview(connection, transaction, documentId, latestVersion.Id, reviewerDeviceId, "Approved", comment, now);

        // Editor rights last "until approval" (user's decision 2026-10-18); a revision needs a new grant.
        Execute(connection, transaction,
            "UPDATE cms_document_editors SET ended_at_utc = @now, end_reason = 'approved' WHERE document_id = @id AND ended_at_utc IS NULL",
            ("@id", documentId.ToString()), ("@now", Format(now)));

        var result = GetLibraryDocument(connection, transaction, documentId);
        transaction.Commit();
        return result;
    }

    /// <summary>Rejects the document's current pending version (not terminal — the author stages a new version and resubmits). Returns null if the document doesn't exist or isn't PendingReview.</summary>
    public LibraryDocumentRecord? RejectLibraryDocumentVersion(Guid documentId, Guid reviewerDeviceId, string comment)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var existing = GetLibraryDocument(connection, transaction, documentId);
        if (existing is null || existing.Status != "PendingReview")
            return null;

        var latestVersion = GetLatestVersion(connection, transaction, documentId)
            ?? throw new InvalidOperationException($"library_documents row {documentId} has no versions — data integrity bug.");

        var now = DateTimeOffset.UtcNow;
        Execute(connection, transaction,
            "UPDATE library_documents SET status = 'Rejected', updated_at_utc = @now WHERE id = @id",
            ("@id", documentId.ToString()), ("@now", Format(now)));

        InsertReview(connection, transaction, documentId, latestVersion.Id, reviewerDeviceId, "Rejected", comment, now);

        var result = GetLibraryDocument(connection, transaction, documentId);
        transaction.Commit();
        return result;
    }

    /// <summary>The teaching document whose currently approved version is this library file, if any.</summary>
    public LibraryDocumentRecord? GetLibraryDocumentByCurrentFile(Guid libraryFileId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM library_documents WHERE current_library_file_id = @file LIMIT 1";
        command.Parameters.AddWithValue("@file", libraryFileId.ToString());
        return command.ExecuteScalar() is string id ? GetLibraryDocument(connection, null, Guid.Parse(id)) : null;
    }

    /// <summary>
    /// 2026-11-18 (Admin/Modifier delete a teaching material): a teaching document is taken out of the library rather
    /// than destroyed — its file is unlisted, it goes back to its author as rejected with the reason, and every version
    /// stays, so the author can fix and resubmit it. Devices drop their copies (<see cref="GetRemovedLibraryFiles"/>).
    /// </summary>
    public bool WithdrawLibraryDocument(Guid documentId, Guid byDeviceId)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var existing = GetLibraryDocument(connection, transaction, documentId);
        if (existing is not { Status: "Published", CurrentLibraryFileId: { } fileId, CurrentVersionId: { } versionId })
            return false;

        var now = DateTimeOffset.UtcNow;
        Execute(connection, transaction, "UPDATE library_files SET is_listed = 0 WHERE id = @id", ("@id", fileId.ToString()));
        Execute(connection, transaction,
            "UPDATE library_documents SET status = 'Rejected', current_version_id = NULL, current_library_file_id = NULL, updated_at_utc = @now WHERE id = @id",
            ("@id", documentId.ToString()), ("@now", Format(now)));
        InsertReview(connection, transaction, documentId, versionId, byDeviceId, "Rejected", "Staženo z knihovny (smazáno).", now);
        Execute(connection, transaction, "INSERT OR IGNORE INTO library_removed_files (id, removed_at_utc) VALUES (@id, @now)",
            ("@id", fileId.ToString()), ("@now", Format(now)));
        transaction.Commit();
        return true;
    }

    public void AddRemovedLibraryFile(Guid id)
    {
        using var connection = OpenConnection();
        Execute(connection, "INSERT OR IGNORE INTO library_removed_files (id, removed_at_utc) VALUES (@id, @now)",
            ("@id", id.ToString()), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>Every library file ever taken out of the library — small (a few per month at most), so always sent whole.</summary>
    public IReadOnlyList<Guid> GetRemovedLibraryFiles()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM library_removed_files";
        var ids = new List<Guid>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            ids.Add(Guid.Parse(reader.GetString(0)));
        return ids;
    }

    private static void InsertReview(SqliteConnection connection, SqliteTransaction transaction, Guid documentId, Guid versionId, Guid reviewerDeviceId, string decision, string? comment, DateTimeOffset now)
        => Execute(connection, transaction,
            "INSERT INTO library_document_reviews (id, library_document_id, version_id, reviewer_device_id, decision, comment, decided_at_utc) VALUES (@id, @docId, @versionId, @reviewer, @decision, @comment, @now)",
            ("@id", Guid.NewGuid().ToString()), ("@docId", documentId.ToString()), ("@versionId", versionId.ToString()),
            ("@reviewer", reviewerDeviceId.ToString()), ("@decision", decision), ("@comment", (object?)comment ?? DBNull.Value), ("@now", Format(now)));

    public LibraryDocumentRecord? GetLibraryDocument(Guid id)
    {
        using var connection = OpenConnection();
        return GetLibraryDocument(connection, null, id);
    }

    private static LibraryDocumentRecord? GetLibraryDocument(SqliteConnection connection, SqliteTransaction? transaction, Guid id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, title, folder_path, status, current_version_id, current_library_file_id, created_by_device_id, submitted_by_device_id, submitted_at_utc, created_at_utc, updated_at_utc FROM library_documents WHERE id = @id";
        command.Parameters.AddWithValue("@id", id.ToString());

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadLibraryDocument(reader) : null;
    }

    private static LibraryDocumentVersionRecord? GetLatestVersion(SqliteConnection connection, SqliteTransaction transaction, Guid documentId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, library_document_id, version_number, library_file_id, author_device_id, created_at_utc, change_note FROM library_document_versions WHERE library_document_id = @id ORDER BY version_number DESC LIMIT 1";
        command.Parameters.AddWithValue("@id", documentId.ToString());

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadVersion(reader) : null;
    }

    /// <summary>Every document this device created or submitted — the "Moje koncepty" list, newest first.</summary>
    public IReadOnlyList<LibraryDocumentRecord> SearchLibraryDocumentsByOwner(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, title, folder_path, status, current_version_id, current_library_file_id, created_by_device_id, submitted_by_device_id, submitted_at_utc, created_at_utc, updated_at_utc
            FROM library_documents WHERE created_by_device_id = @id OR submitted_by_device_id = @id ORDER BY updated_at_utc DESC
            """;
        command.Parameters.AddWithValue("@id", deviceId.ToString());

        var results = new List<LibraryDocumentRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(ReadLibraryDocument(reader));
        return results;
    }

    /// <summary>Every document currently awaiting review, oldest-submitted first (fairness: first in, first reviewed).</summary>
    public IReadOnlyList<LibraryDocumentRecord> SearchPendingLibraryDocuments()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, title, folder_path, status, current_version_id, current_library_file_id, created_by_device_id, submitted_by_device_id, submitted_at_utc, created_at_utc, updated_at_utc
            FROM library_documents WHERE status = 'PendingReview' ORDER BY submitted_at_utc ASC
            """;

        var results = new List<LibraryDocumentRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(ReadLibraryDocument(reader));
        return results;
    }

    /// <summary>Every document not yet published: still a Draft, awaiting review, or sent back (Rejected — its editor keeps working on it). Most recently touched first.</summary>
    public IReadOnlyList<LibraryDocumentRecord> SearchInProgressLibraryDocuments()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, title, folder_path, status, current_version_id, current_library_file_id, created_by_device_id, submitted_by_device_id, submitted_at_utc, created_at_utc, updated_at_utc
            FROM library_documents WHERE status IN ('Draft', 'PendingReview', 'Rejected') ORDER BY updated_at_utc DESC
            """;

        var results = new List<LibraryDocumentRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(ReadLibraryDocument(reader));
        return results;
    }

    public IReadOnlyList<LibraryDocumentVersionRecord> GetLibraryDocumentVersions(Guid documentId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, library_document_id, version_number, library_file_id, author_device_id, created_at_utc, change_note FROM library_document_versions WHERE library_document_id = @id ORDER BY version_number ASC";
        command.Parameters.AddWithValue("@id", documentId.ToString());

        var results = new List<LibraryDocumentVersionRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(ReadVersion(reader));
        return results;
    }

    public IReadOnlyList<LibraryDocumentReviewRecord> GetLibraryDocumentReviews(Guid documentId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, library_document_id, version_id, reviewer_device_id, decision, comment, decided_at_utc FROM library_document_reviews WHERE library_document_id = @id ORDER BY decided_at_utc ASC";
        command.Parameters.AddWithValue("@id", documentId.ToString());

        var results = new List<LibraryDocumentReviewRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(ReadReview(reader));
        return results;
    }

    /// <summary>Admin-only audit search (2026-10-01) — <paramref name="query"/> matches the OWNING document's title as a case-insensitive substring; null/empty returns every logged decision, newest first. The approval-workflow twin of <see cref="SearchDocumentDownloads"/>.</summary>
    public IReadOnlyList<LibraryDocumentReviewRecord> SearchLibraryDocumentReviews(string? query)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = string.IsNullOrWhiteSpace(query)
            ? "SELECT r.id, r.library_document_id, r.version_id, r.reviewer_device_id, r.decision, r.comment, r.decided_at_utc FROM library_document_reviews r ORDER BY r.decided_at_utc DESC"
            : """
              SELECT r.id, r.library_document_id, r.version_id, r.reviewer_device_id, r.decision, r.comment, r.decided_at_utc
              FROM library_document_reviews r JOIN library_documents d ON d.id = r.library_document_id
              WHERE d.title LIKE @query ORDER BY r.decided_at_utc DESC
              """;
        if (!string.IsNullOrWhiteSpace(query))
            command.Parameters.AddWithValue("@query", $"%{query}%");

        var results = new List<LibraryDocumentReviewRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(ReadReview(reader));
        return results;
    }

    private static LibraryDocumentRecord ReadLibraryDocument(SqliteDataReader reader) => new(
        Guid.Parse((string)reader["id"]),
        (string)reader["title"],
        (string)reader["folder_path"],
        (string)reader["status"],
        reader["current_version_id"] is DBNull ? null : Guid.Parse((string)reader["current_version_id"]),
        reader["current_library_file_id"] is DBNull ? null : Guid.Parse((string)reader["current_library_file_id"]),
        Guid.Parse((string)reader["created_by_device_id"]),
        reader["submitted_by_device_id"] is DBNull ? null : Guid.Parse((string)reader["submitted_by_device_id"]),
        reader["submitted_at_utc"] is DBNull ? null : DateTimeOffset.Parse((string)reader["submitted_at_utc"], CultureInfo.InvariantCulture),
        DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
        DateTimeOffset.Parse((string)reader["updated_at_utc"], CultureInfo.InvariantCulture));

    private static LibraryDocumentVersionRecord ReadVersion(SqliteDataReader reader) => new(
        Guid.Parse((string)reader["id"]),
        Guid.Parse((string)reader["library_document_id"]),
        Convert.ToInt32(reader["version_number"]),
        Guid.Parse((string)reader["library_file_id"]),
        Guid.Parse((string)reader["author_device_id"]),
        DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
        reader["change_note"] is DBNull ? null : (string)reader["change_note"]);

    private static LibraryDocumentReviewRecord ReadReview(SqliteDataReader reader) => new(
        Guid.Parse((string)reader["id"]),
        Guid.Parse((string)reader["library_document_id"]),
        Guid.Parse((string)reader["version_id"]),
        Guid.Parse((string)reader["reviewer_device_id"]),
        (string)reader["decision"],
        reader["comment"] is DBNull ? null : (string)reader["comment"],
        DateTimeOffset.Parse((string)reader["decided_at_utc"], CultureInfo.InvariantCulture));

    public Guid CreateActivationRequest(string displayName, string email, string keyFingerprint)
    {
        var id = Guid.NewGuid();
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO activation_requests (id, display_name, email, key_fingerprint, status, created_at_utc, decided_at_utc, assigned_device_id) VALUES (@id, @name, @email, @fp, 'Pending', @created, NULL, NULL)",
            ("@id", id.ToString()), ("@name", displayName), ("@email", email), ("@fp", keyFingerprint), ("@created", Format(DateTimeOffset.UtcNow)));
        return id;
    }

    public ActivationRequestRecord? GetActivationRequest(Guid id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, display_name, email, key_fingerprint, status, created_at_utc, assigned_device_id FROM activation_requests WHERE id = @id";
        command.Parameters.AddWithValue("@id", id.ToString());

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadActivationRequestRecord(reader) : null;
    }

    public IReadOnlyList<ActivationRequestRecord> GetPendingActivationRequests()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, display_name, email, key_fingerprint, status, created_at_utc, assigned_device_id FROM activation_requests WHERE status = 'Pending' ORDER BY created_at_utc";

        var results = new List<ActivationRequestRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add(ReadActivationRequestRecord(reader));
        return results;
    }

    /// <summary>Atomically approves a still-pending request: mints a new device credential (same underlying <see cref="CreateDevice"/> as the old invite-code path) and records it against the request. Returns null if the request doesn't exist or was already decided (approved/rejected) — e.g. a double-tap on "Potvrdit", or someone else already acted on it.</summary>
    public (Guid DeviceId, string Secret, string RecoveryToken)? ApproveActivationRequest(Guid id)
    {
        using var connection = OpenConnection();
        using var checkCommand = connection.CreateCommand();
        checkCommand.CommandText = "SELECT display_name FROM activation_requests WHERE id = @id AND status = 'Pending'";
        checkCommand.Parameters.AddWithValue("@id", id.ToString());
        using var reader = checkCommand.ExecuteReader();
        if (!reader.Read())
            return null;
        var displayName = (string)reader["display_name"];
        reader.Close();

        var (deviceId, secret, recoveryToken) = CreateDevice(displayName);

        Execute(connection,
            "UPDATE activation_requests SET status = 'Approved', decided_at_utc = @now, assigned_device_id = @device, device_secret = @secret, device_recovery_token = @recovery WHERE id = @id",
            ("@now", Format(DateTimeOffset.UtcNow)), ("@device", deviceId.ToString()), ("@id", id.ToString()), ("@secret", secret), ("@recovery", recoveryToken));

        return (deviceId, secret, recoveryToken);
    }

    /// <summary>Reads back the plaintext secret + recovery token an approved activation request is holding for its still-polling device — see the `device_secret`/`device_recovery_token` columns' own remarks in <see cref="Initialize"/> for why these genuinely need to be recoverable, unlike a device's own stored secret hash. Returns null for a request that isn't Approved (or doesn't exist) — never partially exposes either value before a human has actually decided.</summary>
    public (string Secret, string RecoveryToken)? GetActivationRequestSecret(Guid id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT device_secret, device_recovery_token FROM activation_requests WHERE id = @id AND status = 'Approved'";
        command.Parameters.AddWithValue("@id", id.ToString());

        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader["device_secret"] is not string secret || reader["device_recovery_token"] is not string recoveryToken)
            return null;
        return (secret, recoveryToken);
    }

    /// <summary>Parks the role an admin picked for a not-yet-existing member's device — see <c>pending_member_roles</c>'s own schema remarks. Overwrites any earlier pending entry for the same name (the admin re-ran "Vytvořit WireGuard přístup" for the same person, e.g. after a mistake).</summary>
    public void SetPendingMemberRole(string name, int role)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO pending_member_roles (name_normalized, role, created_at_utc) VALUES (@name, @role, @now)
            ON CONFLICT(name_normalized) DO UPDATE SET role = @role, created_at_utc = @now
            """,
            ("@name", NormalizeMemberName(name)), ("@role", role), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>One-time read: returns and deletes the pending role for this name if one exists and isn't stale (48h — generous for "admin sets this up, then walks the new member through install", but short enough that a name reused much later never silently inherits it).</summary>
    public int? TryConsumePendingMemberRole(string name)
    {
        using var connection = OpenConnection();
        var normalized = NormalizeMemberName(name);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT role, created_at_utc FROM pending_member_roles WHERE name_normalized = @name";
        command.Parameters.AddWithValue("@name", normalized);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        var role = (int)(long)reader["role"];
        var createdAtUtc = DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture);
        reader.Close();

        Execute(connection, "DELETE FROM pending_member_roles WHERE name_normalized = @name", ("@name", normalized));
        return DateTimeOffset.UtcNow - createdAtUtc <= TimeSpan.FromHours(48) ? role : null;
    }

    private static string NormalizeMemberName(string name) => name.Trim().ToLowerInvariant();

    /// <summary>
    /// Whether <paramref name="email"/> already belongs to at least one APPROVED device — same two
    /// e-mail sources <see cref="GetSiblingDevices"/> already trusts (a device's own self-reported
    /// <c>device_emails</c> row, or the e-mail an already-Approved <c>activation_requests</c> row was
    /// created with). Used by <c>POST /activation/request</c> to auto-approve a NEW device for an
    /// already-known person (2026-11-21, user's own explicit choice: matching e-mail alone is enough,
    /// no backup-passphrase proof required) while a genuinely new e-mail still waits for an admin, per
    /// the 2026-11-18 tightening's own remarks.
    /// </summary>
    public bool HasApprovedDeviceForEmail(string email)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1 FROM activation_requests WHERE status = 'Approved' AND lower(trim(email)) = @email
            UNION
            SELECT 1 FROM device_emails WHERE lower(trim(email)) = @email
            LIMIT 1
            """;
        command.Parameters.AddWithValue("@email", email.Trim().ToLowerInvariant());
        using var reader = command.ExecuteReader();
        return reader.Read();
    }

    /// <summary>Returns false if the request doesn't exist or was already decided — same "someone/something else got there first" reasoning as <see cref="ApproveActivationRequest"/>.</summary>
    public bool RejectActivationRequest(Guid id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE activation_requests SET status = 'Rejected', decided_at_utc = @now WHERE id = @id AND status = 'Pending'";
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    // --- Password reset (2026-12-20) — see the password_reset_requests table remarks.

    public static readonly TimeSpan PasswordResetCodeLifetime = TimeSpan.FromMinutes(30);
    public const int PasswordResetMaxAttempts = 5;
    private static readonly TimeSpan PasswordResetOpenLifetime = TimeSpan.FromHours(24);

    public sealed record PasswordResetRecord(Guid Id, string Email, string ProfileName, DateTimeOffset CreatedAtUtc, bool CodeIssued, bool PushDelivered);

    public enum PasswordResetVerifyResult { Ok, Wrong, Locked, ExpiredOrUnknown }

    private static string HashPasswordResetCode(Guid id, string code)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{id:N}:{code.Trim()}")));

    /// <summary>
    /// Opens a request for a KNOWN member e-mail and supersedes that e-mail's earlier open ones. Returns null (nothing stored)
    /// for an unknown e-mail or when the caller asked too often — the endpoint answers the same either way, so it cannot
    /// be used to find out who is a member.
    /// </summary>
    public Guid? CreatePasswordResetRequest(string email, string profileName)
    {
        var normalized = email.Trim().ToLowerInvariant();
        if (normalized.Length == 0 || !HasApprovedDeviceForEmail(normalized)) return null;

        using var connection = OpenConnection();
        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM password_reset_requests WHERE email = @email AND created_at_utc > @since";
            count.Parameters.AddWithValue("@email", normalized);
            count.Parameters.AddWithValue("@since", Format(DateTimeOffset.UtcNow.AddHours(-1)));
            if (Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture) >= 3) return null;
        }

        Execute(connection, "UPDATE password_reset_requests SET status = 'Superseded' WHERE email = @email AND status IN ('Pending', 'Issued')", ("@email", normalized));
        var id = Guid.NewGuid();
        Execute(connection,
            "INSERT INTO password_reset_requests (id, email, profile_name, status, created_at_utc) VALUES (@id, @email, @name, 'Pending', @now)",
            ("@id", id.ToString()), ("@email", normalized), ("@name", profileName.Trim()), ("@now", Format(DateTimeOffset.UtcNow)));
        return id;
    }

    /// <summary>Requests an admin can still act on: Pending, or Issued (a code can be given again), created in the last 24 h.</summary>
    public IReadOnlyList<PasswordResetRecord> GetOpenPasswordResets()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, email, profile_name, status, created_at_utc, push_delivered FROM password_reset_requests
            WHERE status IN ('Pending', 'Issued') AND created_at_utc > @since ORDER BY created_at_utc
            """;
        command.Parameters.AddWithValue("@since", Format(DateTimeOffset.UtcNow - PasswordResetOpenLifetime));
        var result = new List<PasswordResetRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new PasswordResetRecord(
                Guid.Parse((string)reader["id"]),
                (string)reader["email"],
                (string)reader["profile_name"],
                DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
                string.Equals((string)reader["status"], "Issued", StringComparison.Ordinal),
                Convert.ToInt32(reader["push_delivered"], CultureInfo.InvariantCulture) != 0));
        }
        return result;
    }

    /// <summary>Every device the relay already associates with this e-mail (an approved activation, or whatever a device last reported via <c>/me/email</c>) — the targets for the auto-push in <see cref="CreatePasswordResetRequest"/>. May be empty (e.g. the device that first activated this e-mail was replaced and the new one never called /me/email); the caller falls back to the admin's manual "Vydat kód" in that case.</summary>
    public IReadOnlyList<Guid> GetDeviceIdsForEmail(string email)
    {
        var normalized = email.Trim().ToLowerInvariant();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT assigned_device_id AS device_id FROM activation_requests WHERE status = 'Approved' AND assigned_device_id IS NOT NULL AND lower(trim(email)) = @email
            UNION
            SELECT device_id FROM device_emails WHERE lower(trim(email)) = @email
            """;
        command.Parameters.AddWithValue("@email", normalized);
        var result = new List<Guid>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(Guid.Parse((string)reader["device_id"]));
        return result;
    }

    /// <summary>Marks that the auto-push in <see cref="CreatePasswordResetRequest"/> had at least one device to send to — see <see cref="PasswordResetRecord.PushDelivered"/>.</summary>
    public void MarkPasswordResetPushDelivered(Guid id)
    {
        using var connection = OpenConnection();
        Execute(connection, "UPDATE password_reset_requests SET push_delivered = 1 WHERE id = @id", ("@id", id.ToString()));
    }

    /// <summary>Mints a fresh 8-digit code for an open request (the previous one stops working) and returns it once; null when the request is no longer open.</summary>
    public (string Code, DateTimeOffset ExpiresAtUtc)? IssuePasswordResetCode(Guid id)
    {
        var code = RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8", CultureInfo.InvariantCulture);
        var expires = DateTimeOffset.UtcNow + PasswordResetCodeLifetime;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE password_reset_requests SET status = 'Issued', code_hash = @hash, attempts = 0, expires_at_utc = @expires
            WHERE id = @id AND status IN ('Pending', 'Issued') AND created_at_utc > @since
            """;
        command.Parameters.AddWithValue("@hash", HashPasswordResetCode(id, code));
        command.Parameters.AddWithValue("@expires", Format(expires));
        command.Parameters.AddWithValue("@id", id.ToString());
        command.Parameters.AddWithValue("@since", Format(DateTimeOffset.UtcNow - PasswordResetOpenLifetime));
        return command.ExecuteNonQuery() > 0 ? (code, expires) : null;
    }

    public bool RejectPasswordReset(Guid id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE password_reset_requests SET status = 'Rejected', code_hash = NULL WHERE id = @id AND status IN ('Pending', 'Issued')";
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Checks the code the admin dictated. A right code is consumed (single use); five wrong ones lock the request.</summary>
    public PasswordResetVerifyResult VerifyPasswordResetCode(Guid id, string code)
    {
        using var connection = OpenConnection();
        string? hash;
        int attempts;
        DateTimeOffset? expires;
        using (var select = connection.CreateCommand())
        {
            select.CommandText = "SELECT code_hash, attempts, expires_at_utc FROM password_reset_requests WHERE id = @id AND status = 'Issued'";
            select.Parameters.AddWithValue("@id", id.ToString());
            using var reader = select.ExecuteReader();
            if (!reader.Read()) return PasswordResetVerifyResult.ExpiredOrUnknown;
            hash = reader["code_hash"] as string;
            attempts = Convert.ToInt32(reader["attempts"], CultureInfo.InvariantCulture);
            expires = reader["expires_at_utc"] is string text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture) : null;
        }

        if (hash is null || expires is null || expires < DateTimeOffset.UtcNow)
        {
            Execute(connection, "UPDATE password_reset_requests SET status = 'Expired', code_hash = NULL WHERE id = @id", ("@id", id.ToString()));
            return PasswordResetVerifyResult.ExpiredOrUnknown;
        }
        if (attempts >= PasswordResetMaxAttempts) return PasswordResetVerifyResult.Locked;

        var provided = Encoding.UTF8.GetBytes(HashPasswordResetCode(id, code ?? string.Empty));
        if (CryptographicOperations.FixedTimeEquals(provided, Encoding.UTF8.GetBytes(hash)))
        {
            Execute(connection, "UPDATE password_reset_requests SET status = 'Used', code_hash = NULL WHERE id = @id", ("@id", id.ToString()));
            return PasswordResetVerifyResult.Ok;
        }

        var failed = attempts + 1;
        Execute(connection,
            "UPDATE password_reset_requests SET attempts = @attempts, status = CASE WHEN @attempts >= @max THEN 'Locked' ELSE status END, code_hash = CASE WHEN @attempts >= @max THEN NULL ELSE code_hash END WHERE id = @id",
            ("@attempts", failed), ("@max", PasswordResetMaxAttempts), ("@id", id.ToString()));
        return failed >= PasswordResetMaxAttempts ? PasswordResetVerifyResult.Locked : PasswordResetVerifyResult.Wrong;
    }

    private static ActivationRequestRecord ReadActivationRequestRecord(SqliteDataReader reader) => new(
        Guid.Parse((string)reader["id"]),
        (string)reader["display_name"],
        (string)reader["email"],
        (string)reader["key_fingerprint"],
        (string)reader["status"],
        DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
        reader["assigned_device_id"] is DBNull ? null : Guid.Parse((string)reader["assigned_device_id"]));

    public void UpsertDirectoryEntry(Guid deviceId, string displayName, byte[] publicKey, string? appVersion, string? formalName = null, string? platform = null, bool hasSharedLibraryKey = false)
    {
        using var connection = OpenConnection();
        // Deliberately does NOT touch arim_contact_id — that's set once, separately, by
        // SetDirectoryArimLink right after a successful reconciliation, and must survive every
        // ordinary republish (every reconnect) in between.
        Execute(connection,
            """
            INSERT INTO directory_entries (device_id, display_name, public_key, updated_at_utc, app_version, formal_name, platform, has_shared_library_key) VALUES (@id, @name, @key, @now, @version, @formal, @platform, @haskey)
            ON CONFLICT(device_id) DO UPDATE SET display_name = @name, public_key = @key, updated_at_utc = @now, app_version = @version, formal_name = @formal, platform = @platform, has_shared_library_key = @haskey
            """,
            ("@id", deviceId.ToString()), ("@name", displayName), ("@key", publicKey), ("@now", Format(DateTimeOffset.UtcNow)), ("@version", (object?)appVersion ?? DBNull.Value), ("@formal", (object?)formalName ?? DBNull.Value), ("@platform", (object?)platform ?? DBNull.Value), ("@haskey", hasSharedLibraryKey ? 1 : 0));
    }

    /// <summary>Links a device to the "Soukromé kontakty ARIM" row it successfully reconciled against (2026-10-08) — see directory_entries.arim_contact_id's own schema remarks for why this is separate from the ordinary UpsertDirectoryEntry republish path.</summary>
    public void SetDirectoryArimLink(Guid deviceId, Guid arimContactId)
    {
        using var connection = OpenConnection();
        Execute(connection, "UPDATE directory_entries SET arim_contact_id = @arim WHERE device_id = @id",
            ("@arim", arimContactId.ToString()), ("@id", deviceId.ToString()));
    }

    // --- Admin-assigned device policy (2026-09-24) — see the device_policy table's own remarks.

    /// <summary>This device's admin-assigned policy, or null when no admin has managed it yet (in which case the client keeps deciding locally, rather than being silently demoted).</summary>
    public (int? Role, IReadOnlyList<string> HiddenTabs, bool DocumentReviewer, bool PiccTeam, DateTimeOffset UpdatedAtUtc)? GetDevicePolicy(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT role, hidden_tabs, document_reviewer, picc_team, updated_at_utc FROM device_policy WHERE device_id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;

        var role = reader["role"] is DBNull ? (int?)null : Convert.ToInt32(reader["role"]);
        return (role, DeserializeTabs((string)reader["hidden_tabs"]), Convert.ToInt32(reader["document_reviewer"]) != 0, Convert.ToInt32(reader["picc_team"]) != 0, DateTimeOffset.Parse((string)reader["updated_at_utc"]));
    }

    /// <summary>Creates or replaces one device's policy. A null <paramref name="role"/> means "leave the role to the device itself" while still applying any tab restrictions. A null <paramref name="documentReviewer"/>/<paramref name="piccTeam"/> leaves that capability unchanged (defaults to false for a brand-new row).</summary>
    public void SetDevicePolicy(Guid deviceId, int? role, IReadOnlyList<string> hiddenTabs, bool? documentReviewer = null, bool? piccTeam = null)
    {
        using var connection = OpenConnection();
        var existing = GetDevicePolicy(deviceId);
        var existingReviewer = documentReviewer ?? existing?.DocumentReviewer ?? false;
        var existingPiccTeam = piccTeam ?? existing?.PiccTeam ?? false;
        Execute(connection,
            """
            INSERT INTO device_policy (device_id, role, hidden_tabs, document_reviewer, picc_team, updated_at_utc) VALUES (@id, @role, @tabs, @reviewer, @picc, @now)
            ON CONFLICT(device_id) DO UPDATE SET role = @role, hidden_tabs = @tabs, document_reviewer = @reviewer, picc_team = @picc, updated_at_utc = @now
            """,
            ("@id", deviceId.ToString()),
            ("@role", role is null ? DBNull.Value : role.Value),
            ("@tabs", System.Text.Json.JsonSerializer.Serialize(hiddenTabs)),
            ("@reviewer", existingReviewer ? 1 : 0),
            ("@picc", existingPiccTeam ? 1 : 0),
            ("@now", Format(DateTimeOffset.UtcNow)));
    }

    // --- One person, several devices (2026-10-26): devices that share an e-mail are the same person.

    public void SetDeviceEmail(Guid deviceId, string email)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO device_emails (device_id, email, updated_at_utc) VALUES (@id, @email, @now)
            ON CONFLICT(device_id) DO UPDATE SET email = @email, updated_at_utc = @now
            """,
            ("@id", deviceId.ToString()), ("@email", email.Trim().ToLowerInvariant()), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>
    /// The other devices of the same person: every device sharing an e-mail with <paramref name="deviceId"/>, where a
    /// device's e-mails are what it reported itself (<c>device_emails</c>), the one it was activated with, and the e-mail
    /// of the ARIM contact it is linked to.
    /// </summary>
    public IReadOnlyList<Guid> GetSiblingDevices(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            WITH pe(device_id, email) AS (
                SELECT device_id, lower(trim(email)) FROM device_emails
                UNION
                SELECT assigned_device_id, lower(trim(email)) FROM activation_requests WHERE status = 'Approved' AND assigned_device_id IS NOT NULL
                UNION
                SELECT e.device_id, lower(trim(sc.email)) FROM directory_entries e JOIN shared_contacts sc ON sc.id = e.arim_contact_id WHERE sc.email IS NOT NULL
            )
            SELECT DISTINCT b.device_id FROM pe a JOIN pe b ON a.email = b.email AND b.device_id <> a.device_id
            WHERE a.device_id = @id AND a.email <> ''
            """;
        command.Parameters.AddWithValue("@id", deviceId.ToString());

        var results = new List<Guid>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (Guid.TryParse(reader.GetString(0), out var sibling)) results.Add(sibling);
        return results;
    }

    /// <summary>
    /// A brand-new device of a known person starts with that person's policy (role, reviewer, PICC, hidden tabs) instead
    /// of "unmanaged". Never when it already has a policy, and NEVER an Admin role: knowing an admin's e-mail must not be
    /// enough to become admin — an admin confirms that in Správa členů, which then keeps all the person's devices equal.
    /// Returns whether a policy was copied.
    /// </summary>
    public bool InheritPolicyFromSibling(Guid deviceId)
    {
        if (GetDevicePolicy(deviceId) is not null) return false;

        foreach (var sibling in GetSiblingDevices(deviceId)
                     .Select(id => (Id: id, Policy: GetDevicePolicy(id)))
                     .Where(s => s.Policy is not null)
                     .OrderByDescending(s => s.Policy!.Value.UpdatedAtUtc))
        {
            var policy = sibling.Policy!.Value;
            SetDevicePolicy(deviceId, policy.Role == 0 ? null : policy.Role, policy.HiddenTabs, policy.DocumentReviewer, policy.PiccTeam);
            return true;
        }
        return false;
    }

    /// <summary>After an admin sets one device's policy: the person's other devices get the same role and capabilities (their own hidden tabs stay — a phone may hide different tabs than the PC).</summary>
    public void ApplyPolicyToSiblings(Guid deviceId, int? role, bool? documentReviewer, bool? piccTeam)
    {
        foreach (var sibling in GetSiblingDevices(deviceId))
            SetDevicePolicy(sibling, role, GetDevicePolicy(sibling)?.HiddenTabs ?? [], documentReviewer, piccTeam);
    }

    /// <summary>Every registered device with whatever policy it currently has, for the admin's own management screen. Names come from the live directory (a device that has never published shows its registration-time name instead). <c>ArimContactId</c>/<c>ArimContactName</c>/<c>ArimContactEmail</c> (2026-10-17) — same join <see cref="GetAllDevicesWithStatus"/> already does, added here too so "Členové" can be grouped/merged by the same person as "Zařízení".</summary>
    public IReadOnlyList<(Guid DeviceId, string DisplayName, int? Role, IReadOnlyList<string> HiddenTabs, DateTimeOffset? LastSeenUtc, bool DocumentReviewer, bool PiccTeam, string? AppVersion, bool HasSharedLibraryKey, Guid? ArimContactId, string? ArimContactName, string? ArimContactEmail)> GetManagedDevices()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id,
                   COALESCE(e.display_name, d.display_name) AS display_name,
                   p.role              AS role,
                   p.hidden_tabs       AS hidden_tabs,
                   p.document_reviewer AS document_reviewer,
                   p.picc_team         AS picc_team,
                   e.updated_at_utc    AS last_seen,
                   e.app_version       AS app_version,
                   e.has_shared_library_key AS has_shared_library_key,
                   e.arim_contact_id   AS arim_contact_id,
                   sc.display_name     AS arim_contact_name,
                   sc.email            AS arim_contact_email
            FROM devices d
            LEFT JOIN directory_entries e ON e.device_id = d.id
            LEFT JOIN device_policy    p ON p.device_id = d.id
            LEFT JOIN shared_contacts  sc ON sc.id = e.arim_contact_id
            ORDER BY display_name COLLATE NOCASE
            """;

        var results = new List<(Guid, string, int?, IReadOnlyList<string>, DateTimeOffset?, bool, bool, string?, bool, Guid?, string?, string?)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add((
                Guid.Parse((string)reader["id"]),
                (string)reader["display_name"],
                reader["role"] is DBNull ? null : Convert.ToInt32(reader["role"]),
                reader["hidden_tabs"] is DBNull ? Array.Empty<string>() : DeserializeTabs((string)reader["hidden_tabs"]),
                reader["last_seen"] is DBNull ? null : DateTimeOffset.Parse((string)reader["last_seen"]),
                reader["document_reviewer"] is not DBNull && Convert.ToInt32(reader["document_reviewer"]) != 0,
                reader["picc_team"] is not DBNull && Convert.ToInt32(reader["picc_team"]) != 0,
                reader["app_version"] is DBNull ? null : (string)reader["app_version"],
                reader["has_shared_library_key"] is not DBNull && Convert.ToInt32(reader["has_shared_library_key"]) != 0,
                reader["arim_contact_id"] is DBNull ? null : Guid.Parse((string)reader["arim_contact_id"]),
                reader["arim_contact_name"] is DBNull ? null : (string)reader["arim_contact_name"],
                reader["arim_contact_email"] is DBNull ? null : (string)reader["arim_contact_email"]));
        }

        return results;
    }

    /// <summary>Tolerates a malformed/legacy value rather than throwing — a broken policy row must never be able to stop a device from starting up.</summary>
    private static IReadOnlyList<string> DeserializeTabs(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch (System.Text.Json.JsonException)
        {
            return Array.Empty<string>();
        }
    }

    // --- Notice board (2026-09-24) — see the board_posts table's own remarks.

    public Guid InsertBoardPost(Guid authorDeviceId, string contentBlob)
    {
        var id = Guid.NewGuid();
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO board_posts (id, author_device_id, content_blob, created_at_utc) VALUES (@id, @author, @blob, @now)",
            ("@id", id.ToString()), ("@author", authorDeviceId.ToString()), ("@blob", contentBlob), ("@now", Format(DateTimeOffset.UtcNow)));
        return id;
    }

    /// <summary>Newest first. The author's name is resolved against the CURRENT directory, so a later rename applies retroactively.</summary>
    public IReadOnlyList<(Guid Id, Guid AuthorDeviceId, string AuthorDisplayName, string ContentBlob, DateTimeOffset CreatedAtUtc)> GetBoardPosts(int limit)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT b.id, b.author_device_id, b.content_blob, b.created_at_utc,
                   COALESCE(e.display_name, d.display_name, 'Neznámý') AS author_name
            FROM board_posts b
            LEFT JOIN directory_entries e ON e.device_id = b.author_device_id
            LEFT JOIN devices           d ON d.id        = b.author_device_id
            ORDER BY b.created_at_utc DESC
            LIMIT @limit
            """;
        command.Parameters.AddWithValue("@limit", limit);

        var results = new List<(Guid, Guid, string, string, DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add((
                Guid.Parse((string)reader["id"]),
                Guid.Parse((string)reader["author_device_id"]),
                (string)reader["author_name"],
                (string)reader["content_blob"],
                DateTimeOffset.Parse((string)reader["created_at_utc"])));
        }

        return results;
    }

    /// <summary>Replaces a post's (client-encrypted) content in place; the id, author and time stay, so devices that already saw it do not treat it as a new post.</summary>
    public bool UpdateBoardPost(Guid id, string contentBlob)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE board_posts SET content_blob = @blob WHERE id = @id";
        command.Parameters.AddWithValue("@blob", contentBlob);
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Deletes one post. <paramref name="requesterDeviceId"/> null means the caller authenticated as the relay admin and may delete anyone's; otherwise only the author's own post is removed.</summary>
    public bool DeleteBoardPost(Guid id, Guid? requesterDeviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        if (requesterDeviceId is null)
        {
            command.CommandText = "DELETE FROM board_posts WHERE id = @id";
            command.Parameters.AddWithValue("@id", id.ToString());
        }
        else
        {
            command.CommandText = "DELETE FROM board_posts WHERE id = @id AND author_device_id = @author";
            command.Parameters.AddWithValue("@id", id.ToString());
            command.Parameters.AddWithValue("@author", requesterDeviceId.Value.ToString());
        }

        return command.ExecuteNonQuery() > 0;
    }

    // --- PICC roster (2026-10-12) — see the picc_status/picc_roster_pointer tables' own remarks.

    private const string PiccSingletonRowId = "current";

    public void SetPiccStatus(Guid updatedByDeviceId, string contentBlob)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO picc_status (id, content_blob, updated_by_device, updated_at_utc) VALUES (@id, @blob, @by, @now)
            ON CONFLICT(id) DO UPDATE SET content_blob = @blob, updated_by_device = @by, updated_at_utc = @now
            """,
            ("@id", PiccSingletonRowId), ("@blob", contentBlob), ("@by", updatedByDeviceId.ToString()), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>Open read — see the picc_status table's own remarks on why this one is NOT policy-gated.</summary>
    public (string ContentBlob, DateTimeOffset UpdatedAtUtc)? GetPiccStatus()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT content_blob, updated_at_utc FROM picc_status WHERE id = @id";
        command.Parameters.AddWithValue("@id", PiccSingletonRowId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return ((string)reader["content_blob"], DateTimeOffset.Parse((string)reader["updated_at_utc"]));
    }

    public void SetPiccRosterPointer(Guid updatedByDeviceId, Guid libraryFileId)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO picc_roster_pointer (id, library_file_id, updated_by_device, updated_at_utc) VALUES (@id, @fileId, @by, @now)
            ON CONFLICT(id) DO UPDATE SET library_file_id = @fileId, updated_by_device = @by, updated_at_utc = @now
            """,
            ("@id", PiccSingletonRowId), ("@fileId", libraryFileId.ToString()), ("@by", updatedByDeviceId.ToString()), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>Caller (Program.cs) must already have checked the caller is picc_team/Admin before exposing this — see the picc_roster_pointer table's own remarks on why the pointer itself is the real access boundary for the nurses' names.</summary>
    public (Guid LibraryFileId, DateTimeOffset UpdatedAtUtc)? GetPiccRosterPointer()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT library_file_id, updated_at_utc FROM picc_roster_pointer WHERE id = @id";
        command.Parameters.AddWithValue("@id", PiccSingletonRowId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return (Guid.Parse((string)reader["library_file_id"]), DateTimeOffset.Parse((string)reader["updated_at_utc"]));
    }

    // --- Opicentrum roster/volno board cache (2026-10-21) — see opicentrum_roster_board/
    // opicentrum_volno_board's own remarks. Same singleton-row shape as PICC above; the role check
    // that gates both GET and POST lives in Program.cs, not here (consistent with every other table).

    private const string OpicentrumBoardSingletonRowId = "current";

    public void SetOpicentrumRosterBoard(Guid updatedByDeviceId, string contentBlob) => SetOpicentrumBoard("opicentrum_roster_board", updatedByDeviceId, contentBlob);

    public (string ContentBlob, DateTimeOffset UpdatedAtUtc)? GetOpicentrumRosterBoard() => GetOpicentrumBoard("opicentrum_roster_board");

    public void SetOpicentrumVolnoBoard(Guid updatedByDeviceId, string contentBlob) => SetOpicentrumBoard("opicentrum_volno_board", updatedByDeviceId, contentBlob);

    public (string ContentBlob, DateTimeOffset UpdatedAtUtc)? GetOpicentrumVolnoBoard() => GetOpicentrumBoard("opicentrum_volno_board");

    public void SetOpicentrumStaffingConfig(Guid updatedByDeviceId, string contentBlob) => SetOpicentrumBoard("opicentrum_staffing_config", updatedByDeviceId, contentBlob);

    public (string ContentBlob, DateTimeOffset UpdatedAtUtc)? GetOpicentrumStaffingConfig() => GetOpicentrumBoard("opicentrum_staffing_config");

    // table is always one of the compile-time literals above, never caller input.
    private void SetOpicentrumBoard(string table, Guid updatedByDeviceId, string contentBlob)
    {
        using var connection = OpenConnection();
        Execute(connection,
            $"""
            INSERT INTO {table} (id, content_blob, updated_by_device, updated_at_utc) VALUES (@id, @blob, @by, @now)
            ON CONFLICT(id) DO UPDATE SET content_blob = @blob, updated_by_device = @by, updated_at_utc = @now
            """,
            ("@id", OpicentrumBoardSingletonRowId), ("@blob", contentBlob), ("@by", updatedByDeviceId.ToString()), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    private (string ContentBlob, DateTimeOffset UpdatedAtUtc)? GetOpicentrumBoard(string table)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT content_blob, updated_at_utc FROM {table} WHERE id = @id";
        command.Parameters.AddWithValue("@id", OpicentrumBoardSingletonRowId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return ((string)reader["content_blob"], DateTimeOffset.Parse((string)reader["updated_at_utc"]));
    }

    /// <summary>How long since a device last refreshed its directory entry before it's treated as INACTIVE and hidden from the member listing (2026-09-14, the user's ask: "server hlásí jen aktivní uživatele"). A live device republishes on every relay (re)connect — the client forces a reconnect every ~5 min — so an active device is always fresh; only a wiped/abandoned identity (like the ghost founder that caused the black-hole incident) ever goes stale. Generous enough (2 days) that a device merely offline over a weekend reappears the moment it reconnects and republishes.</summary>
    private static readonly TimeSpan DirectoryActiveWindow = TimeSpan.FromDays(2);

    /// <summary>Every ACTIVE published member except the caller — a device never needs to "start a chat" with its own identity, and inactive/dead identities are filtered out (see <see cref="DirectoryActiveWindow"/>) so they never clutter the picker or get re-paired to.</summary>
    public IReadOnlyList<(Guid DeviceId, string DisplayName, byte[] PublicKey, string? FormalName)> GetDirectoryMembers(Guid excludingDeviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        // updated_at_utc is stored in ISO-8601 "O" format at UTC (+00:00), so lexicographic string
        // comparison is chronological — a plain >= cutoff filter selects only recently-seen devices.
        command.CommandText = "SELECT device_id, display_name, public_key, formal_name FROM directory_entries WHERE device_id != @excluded AND updated_at_utc >= @cutoff ORDER BY display_name COLLATE NOCASE";
        command.Parameters.AddWithValue("@excluded", excludingDeviceId.ToString());
        command.Parameters.AddWithValue("@cutoff", Format(DateTimeOffset.UtcNow - DirectoryActiveWindow));

        var results = new List<(Guid, string, byte[], string?)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add((Guid.Parse((string)reader["device_id"]), (string)reader["display_name"], (byte[])reader["public_key"], reader["formal_name"] is DBNull ? null : (string)reader["formal_name"]));
        return results;
    }

    /// <summary>Last directory refresh of EVERY published identity except the caller, active or not (2026-11-02) — <see cref="GetDirectoryMembers"/> hides the inactive ones, which left clients only able to say "missing"; this lets them say for how long.</summary>
    public IReadOnlyList<(byte[] PublicKey, DateTimeOffset LastActiveAtUtc)> GetDirectoryLastSeen(Guid excludingDeviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT public_key, updated_at_utc FROM directory_entries WHERE device_id != @excluded";
        command.Parameters.AddWithValue("@excluded", excludingDeviceId.ToString());

        var results = new List<(byte[], DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add(((byte[])reader["public_key"], DateTimeOffset.Parse((string)reader["updated_at_utc"])));
        return results;
    }

    /// <summary>Stores (or replaces) the shared library key wrapped for one recipient device — see the wrapped_library_keys table's own remarks. The blob is opaque ciphertext to the relay.</summary>
    public void UpsertWrappedLibraryKey(Guid recipientDeviceId, string wrappedBlob)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO wrapped_library_keys (recipient_device_id, wrapped_blob, updated_at_utc) VALUES (@id, @blob, @now)
            ON CONFLICT(recipient_device_id) DO UPDATE SET wrapped_blob = @blob, updated_at_utc = @now
            """,
            ("@id", recipientDeviceId.ToString()), ("@blob", wrappedBlob), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>Returns the wrapped shared library key stored for a device, or null if none has been escrowed for it yet.</summary>
    public string? GetWrappedLibraryKey(Guid recipientDeviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT wrapped_blob FROM wrapped_library_keys WHERE recipient_device_id = @id";
        command.Parameters.AddWithValue("@id", recipientDeviceId.ToString());
        return command.ExecuteScalar() as string;
    }

    /// <summary>
    /// Inserts one diagnostic log entry and, in the same call, prunes the table so it can't grow
    /// unbounded on the Pi's limited disk: anything older than <see cref="DiagnosticLogRetention"/>
    /// is deleted, and if the table still has more than <see cref="DiagnosticLogMaxRows"/> rows
    /// after that (a genuine burst, not just old age), the oldest excess rows go too. A write-time
    /// cost rather than a separate scheduled job — simple, and this table is never write-heavy
    /// enough for that to matter.
    /// </summary>
    public void InsertDiagnosticLog(Guid deviceId, string level, string message, string? context, string? exceptionDetails)
    {
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO diagnostic_logs (id, device_id, level, message, context, exception_details, created_at_utc) VALUES (@id, @device, @level, @message, @context, @ex, @created)",
            ("@id", Guid.NewGuid().ToString()), ("@device", deviceId.ToString()), ("@level", level), ("@message", message),
            ("@context", (object?)context ?? DBNull.Value), ("@ex", (object?)exceptionDetails ?? DBNull.Value), ("@created", Format(DateTimeOffset.UtcNow)));

        var cutoff = Format(DateTimeOffset.UtcNow - DiagnosticLogRetention);
        Execute(connection, "DELETE FROM diagnostic_logs WHERE created_at_utc < @cutoff", ("@cutoff", cutoff));
        Execute(connection,
            "DELETE FROM diagnostic_logs WHERE id IN (SELECT id FROM diagnostic_logs ORDER BY created_at_utc DESC LIMIT -1 OFFSET @max)",
            ("@max", DiagnosticLogMaxRows));
    }

    private const int AppLogMaxLinesPerDeviceKind = 5000;

    /// <summary>
    /// Appends a batch of one device's AppLog lines ("errors" or "metrics"), then trims that
    /// device+kind to its newest <see cref="AppLogMaxLinesPerDeviceKind"/> lines.
    /// <paramref name="appVersion"/> (2026-10-04) is stamped onto every line in this batch — see
    /// <see cref="AppLogUploadRequest"/>'s own remarks on why that's "version at upload time", not a
    /// per-line guarantee.
    /// </summary>
    public void AppendAppLogLines(Guid deviceId, string kind, IReadOnlyList<string> lines, string? appVersion = null)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var now = Format(DateTimeOffset.UtcNow);
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO device_app_logs (device_id, kind, line, received_at_utc, app_version) VALUES (@device, @kind, @line, @at, @version)";
            var pDevice = insert.Parameters.AddWithValue("@device", deviceId.ToString());
            var pKind = insert.Parameters.AddWithValue("@kind", kind);
            var pLine = insert.Parameters.AddWithValue("@line", "");
            var pAt = insert.Parameters.AddWithValue("@at", now);
            var pVersion = insert.Parameters.AddWithValue("@version", (object?)appVersion ?? DBNull.Value);
            foreach (var line in lines)
            {
                pLine.Value = line;
                insert.ExecuteNonQuery();
            }
        }
        using (var trim = connection.CreateCommand())
        {
            trim.Transaction = transaction;
            trim.CommandText = """
                DELETE FROM device_app_logs WHERE device_id = @device AND kind = @kind AND id NOT IN (
                    SELECT id FROM device_app_logs WHERE device_id = @device AND kind = @kind ORDER BY id DESC LIMIT @max)
                """;
            trim.Parameters.AddWithValue("@device", deviceId.ToString());
            trim.Parameters.AddWithValue("@kind", kind);
            trim.Parameters.AddWithValue("@max", AppLogMaxLinesPerDeviceKind);
            trim.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>
    /// The newest <paramref name="limit"/> lines of one device's log, returned oldest-first (reading
    /// order). Each line is prefixed with its stored <c>app_version</c> (2026-10-04), e.g.
    /// <c>"[1.43 (46)] 2026-10-04 10:01:30...	session.resync.start	..."</c>, or <c>"[?] "</c> for a
    /// line from before this column existed — kept as plain text, not a new DTO field, so the
    /// existing admin viewer (<c>HttpRelayAdminService.GetDeviceAppLogAsync</c>, still just
    /// <c>List&lt;string&gt;</c>) shows it with no client-side change at all.
    /// </summary>
    public IReadOnlyList<string> GetAppLogLines(Guid deviceId, string kind, int limit)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT line, app_version FROM device_app_logs WHERE device_id = @device AND kind = @kind ORDER BY id DESC LIMIT @limit";
        command.Parameters.AddWithValue("@device", deviceId.ToString());
        command.Parameters.AddWithValue("@kind", kind);
        command.Parameters.AddWithValue("@limit", limit);
        var lines = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var version = reader.IsDBNull(1) ? "?" : reader.GetString(1);
            lines.Add($"[{version}] {reader.GetString(0)}");
        }
        lines.Reverse();
        return lines;
    }

    private static readonly TimeSpan DiagnosticLogRetention = TimeSpan.FromDays(30);
    private const int DiagnosticLogMaxRows = 5000;

    /// <summary>
    /// Most recent entries, newest first, joined against the CURRENT <c>directory_entries</c> for
    /// display name — resolved at read time rather than stored at write time, same
    /// "don't trust a stale cached name" reasoning <c>DirectoryNameResolver</c> already established
    /// for chat: a device renamed after reporting an error should still show its current name.
    /// Falls back to a short id-based placeholder for a device that's never published to the
    /// directory (reported before its first successful connect, or an old wiped-and-replaced
    /// identity — see DEVELOPMENT_PLAN.md's own notes on what a device wipe does to its identity).
    /// </summary>
    public IReadOnlyList<(Guid Id, string DeviceDisplayName, string Level, string Message, string? Context, string? ExceptionDetails, DateTimeOffset CreatedAtUtc)> GetRecentDiagnosticLogs(int limit)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.id, l.device_id, l.level, l.message, l.context, l.exception_details, l.created_at_utc, d.display_name
            FROM diagnostic_logs l
            LEFT JOIN directory_entries d ON d.device_id = l.device_id
            ORDER BY l.created_at_utc DESC
            LIMIT @limit
            """;
        command.Parameters.AddWithValue("@limit", limit);

        var results = new List<(Guid, string, string, string, string?, string?, DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var deviceId = (string)reader["device_id"];
            var displayName = reader["display_name"] is string name ? name : $"Zařízení {deviceId[..8]}";
            results.Add((
                Guid.Parse((string)reader["id"]),
                displayName,
                (string)reader["level"],
                (string)reader["message"],
                reader["context"] is string ctx ? ctx : null,
                reader["exception_details"] is string ex ? ex : null,
                DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture)));
        }
        return results;
    }

    public void UpsertLogbookChecklist(Guid id, string name, string itemsJson, DateTimeOffset createdAtUtc)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO logbook_checklists (id, name, items_json, created_at_utc, updated_at_utc) VALUES (@id, @name, @items, @created, @now)
            ON CONFLICT(id) DO UPDATE SET name = @name, items_json = @items, updated_at_utc = @now
            """,
            ("@id", id.ToString()), ("@name", name), ("@items", itemsJson), ("@created", Format(createdAtUtc)), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    public IReadOnlyList<(Guid Id, string Name, string ItemsJson, DateTimeOffset CreatedAtUtc)> GetLogbookChecklists()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, items_json, created_at_utc FROM logbook_checklists ORDER BY name";

        var results = new List<(Guid, string, string, DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add((Guid.Parse((string)reader["id"]), (string)reader["name"], (string)reader["items_json"], DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture)));
        return results;
    }

    public void UpsertLogbookProcedureType(Guid id, string name, string abbreviation, string category, DateTimeOffset createdAtUtc)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO logbook_procedure_types (id, name, abbreviation, category, created_at_utc, updated_at_utc) VALUES (@id, @name, @abbr, @category, @created, @now)
            ON CONFLICT(id) DO UPDATE SET name = @name, abbreviation = @abbr, category = @category, updated_at_utc = @now
            """,
            ("@id", id.ToString()), ("@name", name), ("@abbr", abbreviation), ("@category", category), ("@created", Format(createdAtUtc)), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    public IReadOnlyList<(Guid Id, string Name, string Abbreviation, string Category, DateTimeOffset CreatedAtUtc)> GetLogbookProcedureTypes()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, abbreviation, category, created_at_utc FROM logbook_procedure_types ORDER BY name";

        var results = new List<(Guid, string, string, string, DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add((Guid.Parse((string)reader["id"]), (string)reader["name"], (string)reader["abbreviation"], (string)reader["category"], DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture)));
        return results;
    }

    /// <summary>Removes a checklist from the shared relay catalog (2026-09-10) — see <c>ILogbookCatalogSyncService.DeleteChecklistAsync</c>'s own remarks for why relay-side deletion (not just local) is what actually makes a delete stick.</summary>
    public void DeleteLogbookChecklist(Guid id)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM logbook_checklists WHERE id = @id", ("@id", id.ToString()));
    }

    /// <summary>See <see cref="DeleteLogbookChecklist"/>'s own remarks.</summary>
    public void DeleteLogbookProcedureType(Guid id)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM logbook_procedure_types WHERE id = @id", ("@id", id.ToString()));
    }

    public void UpsertSharedContact(Guid id, string displayName, string? phone, string? note, int sortOrder, DateTimeOffset createdAtUtc, string? email = null)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO shared_contacts (id, display_name, phone, note, sort_order, created_at_utc, updated_at_utc, email) VALUES (@id, @name, @phone, @note, @sort, @created, @now, @email)
            ON CONFLICT(id) DO UPDATE SET display_name = @name, phone = @phone, note = @note, sort_order = @sort, updated_at_utc = @now, email = @email
            """,
            ("@id", id.ToString()), ("@name", displayName), ("@phone", (object?)phone ?? DBNull.Value), ("@note", (object?)note ?? DBNull.Value),
            ("@sort", sortOrder), ("@created", Format(createdAtUtc)), ("@now", Format(DateTimeOffset.UtcNow)), ("@email", (object?)email ?? DBNull.Value));
    }

    public IReadOnlyList<(Guid Id, string DisplayName, string? Phone, string? Note, int SortOrder, DateTimeOffset CreatedAtUtc, string? Email)> GetSharedContacts()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, display_name, phone, note, sort_order, created_at_utc, email FROM shared_contacts ORDER BY sort_order";

        var results = new List<(Guid, string, string?, string?, int, DateTimeOffset, string?)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add((
                Guid.Parse((string)reader["id"]),
                (string)reader["display_name"],
                reader["phone"] is DBNull ? null : (string)reader["phone"],
                reader["note"] is DBNull ? null : (string)reader["note"],
                Convert.ToInt32(reader["sort_order"]),
                DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
                reader["email"] is DBNull ? null : (string)reader["email"]));
        }
        return results;
    }

    public void DeleteSharedContact(Guid id)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM shared_contacts WHERE id = @id", ("@id", id.ToString()));
    }

    /// <summary>One row per "Stáhnout" tap in DocumentViewerPage (2026-09-30) — see document_downloads' own remarks.</summary>
    public void LogDocumentDownload(Guid id, Guid deviceId, string displayName, string documentTitle, Guid? sourceLibraryFileId, DateTimeOffset downloadedAtUtc)
    {
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO document_downloads (id, device_id, display_name, document_title, source_library_file_id, downloaded_at_utc) VALUES (@id, @deviceId, @name, @title, @libId, @at)",
            ("@id", id.ToString()), ("@deviceId", deviceId.ToString()), ("@name", displayName), ("@title", documentTitle),
            ("@libId", (object?)sourceLibraryFileId?.ToString() ?? DBNull.Value), ("@at", Format(downloadedAtUtc)));
    }

    /// <summary>Admin-only search (2026-09-30) — <paramref name="query"/> matches DocumentTitle as a case-insensitive substring (SQLite LIKE is ASCII-case-insensitive by default; good enough for this, same posture as the shared contact/workplace lists elsewhere in this file). Null/empty query returns everything, newest first.</summary>
    public IReadOnlyList<(Guid Id, Guid DeviceId, string DisplayName, string DocumentTitle, Guid? SourceLibraryFileId, DateTimeOffset DownloadedAtUtc)> SearchDocumentDownloads(string? query)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = string.IsNullOrWhiteSpace(query)
            ? "SELECT id, device_id, display_name, document_title, source_library_file_id, downloaded_at_utc FROM document_downloads ORDER BY downloaded_at_utc DESC"
            : "SELECT id, device_id, display_name, document_title, source_library_file_id, downloaded_at_utc FROM document_downloads WHERE document_title LIKE @query ORDER BY downloaded_at_utc DESC";
        if (!string.IsNullOrWhiteSpace(query))
            command.Parameters.AddWithValue("@query", $"%{query}%");

        var results = new List<(Guid, Guid, string, string, Guid?, DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add((
                Guid.Parse((string)reader["id"]),
                Guid.Parse((string)reader["device_id"]),
                (string)reader["display_name"],
                (string)reader["document_title"],
                reader["source_library_file_id"] is DBNull ? null : Guid.Parse((string)reader["source_library_file_id"]),
                DateTimeOffset.Parse((string)reader["downloaded_at_utc"], CultureInfo.InvariantCulture)));
        }
        return results;
    }

    /// <summary>Upsert — a re-backup with the same email+passphrase (e.g. after rotating identity on purpose) simply overwrites the previous one.</summary>
    public void UpsertIdentityBackup(string lookupKey, string envelopeJson, string? ownerEmail = null)
    {
        using var connection = OpenConnection();
        var owner = string.IsNullOrWhiteSpace(ownerEmail) ? null : ownerEmail.Trim().ToLowerInvariant();
        Execute(connection,
            """
            INSERT INTO identity_backups (lookup_key, envelope_json, updated_at_utc, owner_email) VALUES (@key, @envelope, @now, @owner)
            ON CONFLICT(lookup_key) DO UPDATE SET envelope_json = @envelope, updated_at_utc = @now,
                owner_email = COALESCE(@owner, owner_email)
            """,
            ("@key", lookupKey), ("@envelope", envelopeJson), ("@now", Format(DateTimeOffset.UtcNow)), ("@owner", (object?)owner ?? DBNull.Value));
    }

    /// <summary>
    /// True when <paramref name="lookupKey"/> (SHA-256 of e-mail+password, computed by the app — the same value the backup
    /// is stored under) belongs to a backup that an authenticated device of <paramref name="email"/> uploaded. Presenting
    /// it proves knowledge of that account's password, which is what lets a further device of a KNOWN e-mail be approved
    /// without an admin. A backup uploaded without device auth has no owner and never counts.
    /// </summary>
    public bool IsIdentityBackupOwnedBy(string lookupKey, string email)
    {
        if (string.IsNullOrWhiteSpace(lookupKey) || string.IsNullOrWhiteSpace(email)) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM identity_backups WHERE lookup_key = @key AND owner_email = @email";
        command.Parameters.AddWithValue("@key", lookupKey.Trim());
        command.Parameters.AddWithValue("@email", email.Trim().ToLowerInvariant());
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Admin-only rename (2026-09-30) — only display_name + updated_at_utc change, everything else about the row (phone, note, sort_order) is untouched. A no-op if the id doesn't exist, same "silently do nothing on a stale id" convention as the other admin write endpoints here.</summary>
    public void RenameSharedContact(Guid id, string displayName)
    {
        using var connection = OpenConnection();
        Execute(connection, "UPDATE shared_contacts SET display_name = @name, updated_at_utc = @now WHERE id = @id",
            ("@name", displayName), ("@now", Format(DateTimeOffset.UtcNow)), ("@id", id.ToString()));
    }

    /// <summary>
    /// Stores the sealed chat-history blob for <paramref name="lookupId"/>, moving the one it replaces to <c>previous_blob</c>.
    /// Returns false (nothing written) when that id already belongs to a different e-mail.
    /// </summary>
    public bool UpsertChatHistoryBackup(string lookupId, string ownerEmail, byte[] blob)
    {
        using var connection = OpenConnection();
        var owner = ownerEmail.Trim().ToLowerInvariant();
        using (var check = connection.CreateCommand())
        {
            check.CommandText = "SELECT owner_email FROM chat_history_backups WHERE lookup_id = @id";
            check.Parameters.AddWithValue("@id", lookupId);
            if (check.ExecuteScalar() is string existingOwner && !string.Equals(existingOwner, owner, StringComparison.Ordinal))
                return false;
        }

        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO chat_history_backups (lookup_id, owner_email, blob, updated_at_utc) VALUES (@id, @owner, @blob, @now)
            ON CONFLICT(lookup_id) DO UPDATE SET previous_blob = blob, blob = @blob, updated_at_utc = @now
            """;
        command.Parameters.AddWithValue("@id", lookupId);
        command.Parameters.AddWithValue("@owner", owner);
        command.Parameters.AddWithValue("@blob", blob);
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.ExecuteNonQuery();
        return true;
    }

    public byte[]? GetChatHistoryBackup(string lookupId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT blob FROM chat_history_backups WHERE lookup_id = @id";
        command.Parameters.AddWithValue("@id", lookupId);
        return command.ExecuteScalar() as byte[];
    }

    public string? GetIdentityBackup(string lookupKey)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT envelope_json FROM identity_backups WHERE lookup_key = @key";
        command.Parameters.AddWithValue("@key", lookupKey);
        return command.ExecuteScalar() as string;
    }

    public void UpsertWorkplace(Guid id, string name, string? description, DateTimeOffset createdAtUtc)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO workplaces (id, name, description, created_at_utc, updated_at_utc) VALUES (@id, @name, @description, @created, @now)
            ON CONFLICT(id) DO UPDATE SET name = @name, description = @description, updated_at_utc = @now
            """,
            ("@id", id.ToString()), ("@name", name), ("@description", (object?)description ?? DBNull.Value),
            ("@created", Format(createdAtUtc)), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    public IReadOnlyList<(Guid Id, string Name, string? Description, DateTimeOffset CreatedAtUtc)> GetWorkplaces()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, description, created_at_utc FROM workplaces ORDER BY name";

        var results = new List<(Guid, string, string?, DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add((
                Guid.Parse((string)reader["id"]),
                (string)reader["name"],
                reader["description"] is DBNull ? null : (string)reader["description"],
                DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture)));
        }
        return results;
    }

    public void DeleteWorkplace(Guid id)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM workplaces WHERE id = @id", ("@id", id.ToString()));
    }

    /// <summary>
    /// Either <paramref name="statusText"/> or <paramref name="noteText"/> null leaves whatever is
    /// already stored for that field untouched (a caller that only changes one of the two doesn't
    /// have to resend the other) — a brand-new row with either omitted starts at "". 2026-10-22
    /// bugfix: <paramref name="statusText"/> used to be required non-null, which meant a note could
    /// never be saved on its own (no status chosen yet) — now symmetric with <paramref name="noteText"/>.
    /// </summary>
    public void UpsertRoomStatus(Guid workplaceId, string workplaceName, string? statusText, string? noteText, Guid updatedByDeviceId)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO room_status (workplace_id, workplace_name, status_text, note_text, updated_by_device_id, updated_at_utc)
            VALUES (@id, @name, COALESCE(@status, ''), COALESCE(@note, ''), @by, @now)
            ON CONFLICT(workplace_id) DO UPDATE SET workplace_name = @name, status_text = COALESCE(@status, status_text), note_text = COALESCE(@note, note_text), updated_by_device_id = @by, updated_at_utc = @now
            """,
            ("@id", workplaceId.ToString()), ("@name", workplaceName),
            ("@status", (object?)statusText ?? DBNull.Value),
            ("@note", (object?)noteText ?? DBNull.Value),
            ("@by", updatedByDeviceId.ToString()), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>The "device" recorded as the updater of the automatic midnight reset (<see cref="ResetStaleRoomStatuses"/>); shown as "Automaticky".</summary>
    public static readonly Guid RoomStatusResetActor = Guid.Empty;

    /// <summary>
    /// Midnight reset (2026-11-10, user's ask: "stavy sálu by se měly o půlnoci vyresetovat na volno"): every sál
    /// whose status was last set before <paramref name="cutoffUtc"/> (the start of the current local day) and is
    /// not already plain "Volno" with no note goes back to <paramref name="freeText"/> with the note cleared.
    /// Defined by age rather than by a one-off timer tick, so a relay restart around midnight still catches up.
    /// Returns how many rows changed.
    /// </summary>
    public int ResetStaleRoomStatuses(DateTimeOffset cutoffUtc, string freeText)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE room_status
            SET status_text = @free, note_text = '', updated_by_device_id = @by, updated_at_utc = @now
            WHERE updated_at_utc < @cutoff AND (status_text <> @free OR note_text <> '')
            """;
        command.Parameters.AddWithValue("@free", freeText);
        command.Parameters.AddWithValue("@by", RoomStatusResetActor.ToString());
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@cutoff", Format(cutoffUtc));
        return command.ExecuteNonQuery();
    }

    /// <summary>The updater's name is resolved against the CURRENT directory, same reasoning as <see cref="GetBoardPosts"/>'s own author lookup.</summary>
    public IReadOnlyList<(Guid WorkplaceId, string WorkplaceName, string StatusText, string UpdatedByDisplayName, DateTimeOffset UpdatedAtUtc, string NoteText)> GetRoomStatuses()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT r.workplace_id, r.workplace_name, r.status_text, r.note_text, r.updated_at_utc,
                   CASE WHEN r.updated_by_device_id = '00000000-0000-0000-0000-000000000000' THEN 'Automaticky o půlnoci'
                        ELSE COALESCE(e.display_name, d.display_name, 'Neznámý') END AS updated_by_name
            FROM room_status r
            LEFT JOIN directory_entries e ON e.device_id = r.updated_by_device_id
            LEFT JOIN devices           d ON d.id        = r.updated_by_device_id
            ORDER BY r.workplace_name COLLATE NOCASE
            """;

        var results = new List<(Guid, string, string, string, DateTimeOffset, string)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add((
                Guid.Parse((string)reader["workplace_id"]),
                (string)reader["workplace_name"],
                (string)reader["status_text"],
                (string)reader["updated_by_name"],
                DateTimeOffset.Parse((string)reader["updated_at_utc"], CultureInfo.InvariantCulture),
                (string)reader["note_text"]));
        }
        return results;
    }

    public IReadOnlyList<string> GetRoomStatusOptions()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT text FROM room_status_options ORDER BY sort_order";

        var results = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add((string)reader["text"]);
        return results;
    }

    public void ReplaceRoomStatusOptions(IReadOnlyList<string> options)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "DELETE FROM room_status_options");
        for (var i = 0; i < options.Count; i++)
        {
            Execute(connection, transaction,
                "INSERT INTO room_status_options (id, text, sort_order) VALUES (@id, @text, @order)",
                ("@id", Guid.NewGuid().ToString()), ("@text", options[i]), ("@order", i));
        }
        transaction.Commit();
    }

    /// <summary>Curated note list (2026-10-14) — see room_status_notes' own schema remarks. Same replace-all shape as <see cref="GetRoomStatusOptions"/>/<see cref="ReplaceRoomStatusOptions"/>.</summary>
    public IReadOnlyList<string> GetRoomStatusNoteOptions()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT text FROM room_status_notes ORDER BY sort_order";

        var results = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add((string)reader["text"]);
        return results;
    }

    public void ReplaceRoomStatusNoteOptions(IReadOnlyList<string> options)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "DELETE FROM room_status_notes");
        for (var i = 0; i < options.Count; i++)
        {
            Execute(connection, transaction,
                "INSERT INTO room_status_notes (id, text, sort_order) VALUES (@id, @text, @order)",
                ("@id", Guid.NewGuid().ToString()), ("@text", options[i]), ("@order", i));
        }
        transaction.Commit();
    }

    // --- Unencrypted chat (2026-11-21) — see the plain_chats tables' own schema remarks.

    /// <summary>A device plus every other device of the same person (<see cref="GetSiblingDevices"/>) — the unit a plain chat is shared with.</summary>
    public IReadOnlySet<Guid> GetPersonDevices(Guid deviceId)
    {
        var set = new HashSet<Guid> { deviceId };
        foreach (var sibling in GetSiblingDevices(deviceId)) set.Add(sibling);
        return set;
    }

    public Guid CreatePlainChat(Guid createdByDeviceId, string? title, bool isGroup, IEnumerable<Guid> memberDeviceIds)
    {
        var id = Guid.NewGuid();
        var now = Format(DateTimeOffset.UtcNow);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction,
            "INSERT INTO plain_chats (id, title, is_group, created_by_device_id, created_at_utc) VALUES (@id, @title, @group, @by, @now)",
            ("@id", id.ToString()), ("@title", (object?)title ?? DBNull.Value), ("@group", isGroup ? 1 : 0), ("@by", createdByDeviceId.ToString()), ("@now", now));
        foreach (var member in memberDeviceIds.Distinct())
            Execute(connection, transaction,
                "INSERT OR IGNORE INTO plain_chat_members (chat_id, member_device_id, added_at_utc) VALUES (@chat, @member, @now)",
                ("@chat", id.ToString()), ("@member", member.ToString()), ("@now", now));
        transaction.Commit();
        return id;
    }

    private static PlainChatRecord ReadPlainChat(SqliteDataReader reader, IReadOnlyList<Guid> members) => new(
        Guid.Parse((string)reader["id"]),
        reader["title"] is DBNull ? null : (string)reader["title"],
        Convert.ToInt32(reader["is_group"]) != 0,
        DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
        members,
        Guid.Parse((string)reader["created_by_device_id"]));

    /// <summary>Sets (or, with null, clears) a group's title; a cleared title falls back to the member names.</summary>
    public void RenamePlainChat(Guid chatId, string? title)
    {
        using var connection = OpenConnection();
        Execute(connection, "UPDATE plain_chats SET title = @title WHERE id = @id",
            ("@title", (object?)title ?? DBNull.Value), ("@id", chatId.ToString()));
    }

    public void AddPlainChatMember(Guid chatId, Guid memberDeviceId)
    {
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT OR IGNORE INTO plain_chat_members (chat_id, member_device_id, added_at_utc) VALUES (@chat, @member, @now)",
            ("@chat", chatId.ToString()), ("@member", memberDeviceId.ToString()), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>Removes the given member devices; a chat nobody belongs to any more is deleted with its messages. Returns how many members remain.</summary>
    public int RemovePlainChatMembers(Guid chatId, IEnumerable<Guid> memberDeviceIds)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        foreach (var member in memberDeviceIds)
            Execute(connection, transaction,
                "DELETE FROM plain_chat_members WHERE chat_id = @chat AND member_device_id = @member",
                ("@chat", chatId.ToString()), ("@member", member.ToString()));

        using var count = connection.CreateCommand();
        count.Transaction = transaction;
        count.CommandText = "SELECT COUNT(*) FROM plain_chat_members WHERE chat_id = @chat";
        count.Parameters.AddWithValue("@chat", chatId.ToString());
        var remaining = Convert.ToInt32(count.ExecuteScalar());
        var orphanedFiles = new List<Guid>();
        if (remaining == 0)
        {
            using (var files = connection.CreateCommand())
            {
                files.Transaction = transaction;
                files.CommandText = "SELECT attachment_id FROM plain_messages WHERE chat_id = @chat AND attachment_id IS NOT NULL";
                files.Parameters.AddWithValue("@chat", chatId.ToString());
                using var reader = files.ExecuteReader();
                while (reader.Read())
                    if (Guid.TryParse(reader.GetString(0), out var fileId)) orphanedFiles.Add(fileId);
            }
            Execute(connection, transaction, "DELETE FROM plain_messages WHERE chat_id = @chat", ("@chat", chatId.ToString()));
            Execute(connection, transaction, "DELETE FROM plain_chats WHERE id = @chat", ("@chat", chatId.ToString()));
        }
        transaction.Commit();
        foreach (var fileId in orphanedFiles)
            TryDeleteFile(GetPlainAttachmentPath(fileId));
        return remaining;
    }

    private static List<Guid> LoadPlainChatMembers(SqliteConnection connection, Guid chatId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT member_device_id FROM plain_chat_members WHERE chat_id = @chat";
        command.Parameters.AddWithValue("@chat", chatId.ToString());
        var members = new List<Guid>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (Guid.TryParse(reader.GetString(0), out var member)) members.Add(member);
        return members;
    }

    public PlainChatRecord? GetPlainChat(Guid chatId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, title, is_group, created_at_utc, created_by_device_id FROM plain_chats WHERE id = @id";
        command.Parameters.AddWithValue("@id", chatId.ToString());
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var members = LoadPlainChatMembers(connection, chatId);
        return ReadPlainChat(reader, members);
    }

    /// <summary>Every chat any of <paramref name="devices"/> (one person's devices) is a member of.</summary>
    public IReadOnlyList<PlainChatRecord> GetPlainChatsForDevices(IReadOnlySet<Guid> devices)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        var names = devices.Select((_, i) => $"@d{i}").ToList();
        command.CommandText = $"""
            SELECT DISTINCT c.id, c.title, c.is_group, c.created_at_utc, c.created_by_device_id FROM plain_chats c
            JOIN plain_chat_members m ON m.chat_id = c.id
            WHERE m.member_device_id IN ({string.Join(",", names)})
            """;
        var i = 0;
        foreach (var device in devices) command.Parameters.AddWithValue(names[i++], device.ToString());

        var headers = new List<(Guid Id, string? Title, bool IsGroup, DateTimeOffset Created, Guid CreatedBy)>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                headers.Add((Guid.Parse((string)reader["id"]), reader["title"] is DBNull ? null : (string)reader["title"],
                    Convert.ToInt32(reader["is_group"]) != 0, DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
                    Guid.Parse((string)reader["created_by_device_id"])));

        return headers.Select(h => new PlainChatRecord(h.Id, h.Title, h.IsGroup, h.Created, LoadPlainChatMembers(connection, h.Id), h.CreatedBy)).ToList();
    }

    private const string PlainMessageColumns = "seq, id, chat_id, sender_device_id, body, created_at_utc, attachment_id, attachment_name, attachment_size";

    public PlainMessageRecord AppendPlainMessage(Guid chatId, Guid senderDeviceId, string body, Guid? clientId,
        Guid? attachmentId = null, string? attachmentName = null, long? attachmentSize = null)
    {
        using var connection = OpenConnection();
        if (clientId is { } existingId)
        {
            // Idempotent retry: the same client-generated id never posts twice.
            using var find = connection.CreateCommand();
            find.CommandText = $"SELECT {PlainMessageColumns} FROM plain_messages WHERE id = @id";
            find.Parameters.AddWithValue("@id", existingId.ToString());
            using var found = find.ExecuteReader();
            if (found.Read()) return ReadPlainMessage(found);
        }

        var id = clientId ?? Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO plain_messages (id, chat_id, sender_device_id, body, created_at_utc, attachment_id, attachment_name, attachment_size)
            VALUES (@id, @chat, @sender, @body, @now, @attId, @attName, @attSize);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("@id", id.ToString());
        insert.Parameters.AddWithValue("@chat", chatId.ToString());
        insert.Parameters.AddWithValue("@sender", senderDeviceId.ToString());
        insert.Parameters.AddWithValue("@body", body);
        insert.Parameters.AddWithValue("@now", Format(now));
        insert.Parameters.AddWithValue("@attId", attachmentId is { } a ? a.ToString() : DBNull.Value);
        insert.Parameters.AddWithValue("@attName", (object?)attachmentName ?? DBNull.Value);
        insert.Parameters.AddWithValue("@attSize", attachmentSize is { } size ? size : DBNull.Value);
        var seq = Convert.ToInt64(insert.ExecuteScalar());
        return new PlainMessageRecord(seq, id, chatId, senderDeviceId, body, now, attachmentId, attachmentName, attachmentSize);
    }

    private static PlainMessageRecord ReadPlainMessage(SqliteDataReader reader) => new(
        Convert.ToInt64(reader["seq"]),
        Guid.Parse((string)reader["id"]),
        Guid.Parse((string)reader["chat_id"]),
        Guid.Parse((string)reader["sender_device_id"]),
        (string)reader["body"],
        DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
        reader["attachment_id"] is string attachmentId ? Guid.Parse(attachmentId) : null,
        reader["attachment_name"] as string,
        reader["attachment_size"] is DBNull ? null : Convert.ToInt64(reader["attachment_size"]));

    /// <summary>The message that carries <paramref name="attachmentId"/> inside <paramref name="chatId"/> (null when the attachment is not part of that chat) — the access check for a download.</summary>
    public PlainMessageRecord? FindPlainAttachmentMessage(Guid chatId, Guid attachmentId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {PlainMessageColumns} FROM plain_messages WHERE chat_id = @chat AND attachment_id = @att";
        command.Parameters.AddWithValue("@chat", chatId.ToString());
        command.Parameters.AddWithValue("@att", attachmentId.ToString());
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadPlainMessage(reader) : null;
    }

    /// <summary>With <paramref name="afterSeq"/> &lt;= 0: the newest <paramref name="limit"/> messages (oldest first); otherwise everything after that cursor, oldest first.</summary>
    public IReadOnlyList<PlainMessageRecord> GetPlainMessages(Guid chatId, long afterSeq, int limit)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = afterSeq <= 0
            ? $"SELECT * FROM (SELECT {PlainMessageColumns} FROM plain_messages WHERE chat_id = @chat ORDER BY seq DESC LIMIT @limit) ORDER BY seq"
            : $"SELECT {PlainMessageColumns} FROM plain_messages WHERE chat_id = @chat AND seq > @after ORDER BY seq LIMIT @limit";
        command.Parameters.AddWithValue("@chat", chatId.ToString());
        command.Parameters.AddWithValue("@after", afterSeq);
        command.Parameters.AddWithValue("@limit", limit);

        var results = new List<PlainMessageRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(ReadPlainMessage(reader));
        return results;
    }

    /// <summary>
    /// What a deleted plain-chat message reads as (2026-11-22). The row stays (so the seq cursor and the "last message" preview
    /// keep working, and an app that predates deleting simply shows this text); only the body is replaced. New apps recognise the
    /// exact text and draw it as a deleted message.
    /// </summary>
    public const string DeletedPlainMessageBody = "🚫 Zpráva byla smazána";

    /// <summary>Replaces the body of message <paramref name="seq"/> when it was sent from one of <paramref name="senderDevices"/> (the caller's own devices); false when there is no such message of theirs in this chat.</summary>
    public bool DeletePlainMessage(Guid chatId, long seq, IReadOnlyCollection<Guid> senderDevices)
    {
        if (senderDevices.Count == 0) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        var names = senderDevices.Select((_, i) => $"@d{i}").ToList();
        var inList = string.Join(",", names);

        // An attached file goes with its message (looked up first: the update below clears the reference).
        Guid? attachmentId = null;
        using (var find = connection.CreateCommand())
        {
            find.CommandText = $"SELECT attachment_id FROM plain_messages WHERE chat_id = @chat AND seq = @seq AND sender_device_id IN ({inList})";
            find.Parameters.AddWithValue("@chat", chatId.ToString());
            find.Parameters.AddWithValue("@seq", seq);
            var findIndex = 0;
            foreach (var device in senderDevices)
                find.Parameters.AddWithValue(names[findIndex++], device.ToString());
            if (find.ExecuteScalar() is string stored && Guid.TryParse(stored, out var parsed))
                attachmentId = parsed;
        }

        command.CommandText = $"UPDATE plain_messages SET body = @tomb, attachment_id = NULL, attachment_name = NULL, attachment_size = NULL WHERE chat_id = @chat AND seq = @seq AND sender_device_id IN ({inList})";
        command.Parameters.AddWithValue("@tomb", DeletedPlainMessageBody);
        command.Parameters.AddWithValue("@chat", chatId.ToString());
        command.Parameters.AddWithValue("@seq", seq);
        var index = 0;
        foreach (var device in senderDevices)
            command.Parameters.AddWithValue(names[index++], device.ToString());
        var deleted = command.ExecuteNonQuery() > 0;
        if (deleted && attachmentId is { } id)
            TryDeleteFile(GetPlainAttachmentPath(id));
        return deleted;
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch { /* an orphaned file is harmless; never fail the request over it */ }
    }

    public PlainMessageRecord? GetLastPlainMessage(Guid chatId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {PlainMessageColumns} FROM plain_messages WHERE chat_id = @chat ORDER BY seq DESC LIMIT 1";
        command.Parameters.AddWithValue("@chat", chatId.ToString());
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadPlainMessage(reader) : null;
    }

    /// <summary>The name a device is known by now: its directory name if it has published one, else its registration name.</summary>
    public IReadOnlyDictionary<Guid, string> GetDeviceDisplayNames(IEnumerable<Guid> deviceIds)
    {
        var ids = deviceIds.Distinct().ToList();
        var results = new Dictionary<Guid, string>();
        if (ids.Count == 0) return results;

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        var names = ids.Select((_, i) => $"@d{i}").ToList();
        command.CommandText = $"""
            SELECT d.id, COALESCE(e.display_name, d.display_name) AS name FROM devices d
            LEFT JOIN directory_entries e ON e.device_id = d.id
            WHERE d.id IN ({string.Join(",", names)})
            """;
        for (var i = 0; i < ids.Count; i++) command.Parameters.AddWithValue(names[i], ids[i].ToString());
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (Guid.TryParse(reader.GetString(0), out var id)) results[id] = reader.GetString(1);
        return results;
    }

    /// <summary>Every remote-config key/value, for GET /config — see that table's own schema remarks.</summary>
    public IReadOnlyDictionary<string, string> GetRemoteConfig()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM remote_config";

        var results = new Dictionary<string, string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results[(string)reader["key"]] = (string)reader["value"];
        return results;
    }

    /// <summary>Admin sets or overwrites one flag/value; see POST /admin/config.</summary>
    public void SetRemoteConfigValue(string key, string value)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            INSERT INTO remote_config (key, value, updated_at_utc) VALUES (@key, @value, @now)
            ON CONFLICT(key) DO UPDATE SET value = @value, updated_at_utc = @now
            """,
            ("@key", key), ("@value", value), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>Admin clears one flag/value, reverting every client back to its own built-in default; see DELETE /admin/config/{key}.</summary>
    public void DeleteRemoteConfigValue(string key)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM remote_config WHERE key = @key", ("@key", key));
    }

    private static LibraryFileRecord ReadLibraryFileRecord(SqliteDataReader reader) => new(
        Guid.Parse((string)reader["id"]),
        (string)reader["folder_path"],
        (string)reader["file_name"],
        JsonSerializer.Deserialize<List<string>>((string)reader["tags_json"]) ?? [],
        (long)(reader["size_bytes"] is long l ? l : Convert.ToInt64(reader["size_bytes"])),
        Guid.Parse((string)reader["uploaded_by_device_id"]),
        DateTimeOffset.Parse((string)reader["uploaded_at_utc"], CultureInfo.InvariantCulture));

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    /// <summary>Same as the connection-only overload, but enlisted in an in-progress transaction — used by the Document Library review workflow's multi-statement operations (e.g. approving a version touches both library_files and library_documents atomically).</summary>
    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    private static bool ColumnExists(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table})";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader["name"] as string, column, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static byte[] HashSecret(string secret, byte[] salt)
    {
        using var hmac = new HMACSHA256(salt);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(secret));
    }

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
}
