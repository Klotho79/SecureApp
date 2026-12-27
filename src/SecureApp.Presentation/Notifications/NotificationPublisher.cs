using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.Notifications;

/// <summary>
/// Turns SecureApp's own existing events into Notification Hub rows (NOTIFICATION_HUB_SPEC.md) —
/// called from <c>App.xaml.cs</c>'s already-centralized, always-on event handlers
/// (<c>OnEnvelopeReceived</c> and the background sweeps), the same
/// places that already persist the underlying event regardless of which screen (if any) is open —
/// so a Notification is created the same way a message is: unconditionally, not just while the
/// Notification Hub page happens to be on screen. Best-effort by design (same policy as every other
/// background-sweep helper in this app) — a failure here must never take down the message/pairing
/// handling it's attached to.
///
/// <paramref name="nativeNotificationService"/> across every method below is optional (2026-09-20,
/// Phase 8) — passing it also posts a real OS notification (<see cref="INativeNotificationService"/>)
/// alongside the always-persisted Notification Hub row; omitting it just skips that OS-level
/// surfacing, for any call site that doesn't have one handy or doesn't want it.
///
/// Known limitation, not fixed here: <c>IMessagingService.ReceiveMessageAsync</c>'s idempotency
/// guard can return an already-stored row for a genuine wire-level duplicate delivery, and this
/// class has no reliable way to tell that apart from a first delivery — a rare redelivery could
/// occasionally create a second Notification for the same message. Low-impact (mark-read/archive
/// stay correct either way) and not worth the added complexity to close in this first pass.
/// </summary>
public static class NotificationPublisher
{
    private const int PreviewMaxLength = 140;

    public static Task PublishDirectMessageAsync(
        INotificationRepository notificationRepository,
        string peerDisplayName,
        string plaintextPreview,
        Guid chatSessionId,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var notification = new Notification(
            title: peerDisplayName,
            body: Truncate(plaintextPreview),
            category: NotificationCategory.Chat,
            priority: NotificationPriority.Normal,
            relatedChatSessionId: chatSessionId);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    public static Task PublishGroupMessageAsync(
        INotificationRepository notificationRepository,
        string groupName,
        string senderDisplayName,
        string plaintextPreview,
        Guid chatSessionId,
        Guid groupChatId,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var notification = new Notification(
            title: groupName,
            body: $"{senderDisplayName}: {Truncate(plaintextPreview)}",
            category: NotificationCategory.Group,
            priority: NotificationPriority.Normal,
            relatedChatSessionId: chatSessionId,
            relatedGroupChatId: groupChatId);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    /// <summary>A new message in an UNENCRYPTED chat (2026-11-21) — the chat has no local session/group row, so the row points at its relay id (<see cref="Notification.RelatedPlainChatId"/>). The category (Chat vs. Group) only picks the label and icon; tapping opens the plain chat either way.</summary>
    public static Task PublishPlainChatMessageAsync(
        INotificationRepository notificationRepository,
        string chatTitle,
        string? senderDisplayName,
        string plaintextPreview,
        Guid plainChatId,
        bool isGroup,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var body = isGroup && !string.IsNullOrEmpty(senderDisplayName)
            ? $"{senderDisplayName}: {Truncate(plaintextPreview)}"
            : Truncate(plaintextPreview);
        var notification = new Notification(
            title: chatTitle,
            body: body,
            category: isGroup ? NotificationCategory.Group : NotificationCategory.Chat,
            priority: NotificationPriority.Normal,
            relatedPlainChatId: plainChatId);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    // 2026-11-14: the never-called PublishPairingCompletedAsync / PublishGroupInviteAsync / PublishLibraryFileAddedAsync were
    // removed. Pairing and group membership now heal silently (the user must not notice them), and no event announces a new
    // library file. If one of them is wanted again, it is in git history before 0.1.34.

    /// <summary>A genuine system-level problem (e.g. an auto-heal failure — see <c>App.xaml.cs</c>'s own diagnostics-reporter call sites) surfaced into the same feed the user already checks for everything else, instead of only living in the separate Settings diagnostics log. <see cref="NotificationPriority.Important"/> — system errors belong in the IMPORTANT section, not buried among ordinary chat traffic.
    /// <para>2026-10-17, user's own ask ("systemove zpravy a logy nema jit nikomu krom admina"): gated
    /// on the CALLING device's own role — an ordinary member's device never gets a Notification Hub row
    /// (or OS notification) for this, only an Admin device does. Same policy <c>App.SyncAdminAlertsAsync</c>
    /// already enforces for cross-device diagnostic alerts; this closes the gap for same-device system
    /// warnings (Opicentrum sync/note-push failures) that used to show to whichever member hit them.</para>
    /// </summary>
    public static Task PublishSystemWarningAsync(
        INotificationRepository notificationRepository,
        ICurrentUserService currentUserService,
        string title,
        string body,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        if (currentUserService.Current.Role != Role.Admin) return Task.CompletedTask;

        // Normal, not Important (2026-09-21, user's own ask) — system notifications (sync results,
        // relay events, ...) are informational and must never count toward the Důležité badge; see
        // NotificationRepository's own remarks for the matching query-level exclusion (defense in
        // depth against a future is_manually_important flip still counting one).
        var notification = new Notification(
            title: title,
            body: body,
            category: NotificationCategory.System,
            priority: NotificationPriority.Normal);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    /// <summary>An admin announcement (2026-11-28) reaching a device that is in the background: a real OS notification so it is seen at once; the full text opens in the announcement window the next time the app comes to the front. Level picks the priority (Critical counts toward the Důležité badge).</summary>
    public static Task PublishAnnouncementAsync(
        INotificationRepository notificationRepository,
        string title,
        string body,
        AnnouncementLevel level,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var priority = level switch
        {
            AnnouncementLevel.Critical => NotificationPriority.Critical,
            AnnouncementLevel.Important => NotificationPriority.Important,
            _ => NotificationPriority.Normal,
        };
        var notification = new Notification(
            title: title,
            body: Truncate(body),
            category: NotificationCategory.System,
            priority: priority);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    /// <summary>
    /// Admin-only alert about another (or this) device's problem, built from the shared diagnostics log
    /// (2026-10-16): Warning → Normal, Error → Important, Critical → Critical. Only the admin's own
    /// device ever raises these (see <c>App.SyncAdminAlertsAsync</c>), so ordinary members never see
    /// background trouble they can do nothing about.
    /// </summary>
    public static async Task<Guid> PublishAdminAlertAsync(
        INotificationRepository notificationRepository,
        DiagnosticLogLevel level,
        string deviceName,
        string message,
        int occurrences = 1,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var (prefix, priority) = level switch
        {
            DiagnosticLogLevel.Critical => ("Kritická chyba", NotificationPriority.Critical),
            DiagnosticLogLevel.Error => ("Chyba", NotificationPriority.Important),
            _ => ("Upozornění", NotificationPriority.Normal)
        };
        var count = occurrences > 1 ? $" ({occurrences}×)" : string.Empty;
        var notification = new Notification(
            title: $"{prefix}{count} — {deviceName}",
            body: message.ReplaceLineEndings(" ") is { Length: > 400 } oneLine ? oneLine[..400] + "…" : message.ReplaceLineEndings(" "),
            category: NotificationCategory.System,
            priority: priority);
        await TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
        return notification.Id;
    }

    /// <summary>
    /// A new member asks for access (2026-11-18) — only the admin's device raises this (<c>App.SyncAccessRequestsAsync</c>).
    /// System category like every other admin notice, so it stays out of the Důležité count; the OS notification still shows.
    /// </summary>
    public static Task PublishAccessRequestAsync(
        INotificationRepository notificationRepository,
        string displayName,
        string email,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var notification = new Notification(
            title: "Žádost o přístup",
            body: $"{displayName} ({email}) čeká na schválení — Nastavení → Admin → Členové.",
            category: NotificationCategory.System,
            priority: NotificationPriority.Normal);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    /// <summary>A member forgot their password and waits for a one-time code (2026-12-20) — only the admin's device raises this (<c>App.SyncPasswordResetsAsync</c>), and only when the relay had no device to auto-push the code to (<c>PasswordResetSummary.PushDelivered</c> false, 2026-12-26) — the normal case now reaches the person directly via <see cref="PublishPasswordResetCodeAsync"/>.</summary>
    public static Task PublishPasswordResetRequestAsync(
        INotificationRepository notificationRepository,
        string profileName,
        string email,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var notification = new Notification(
            title: "Zapomenuté heslo",
            body: $"{profileName} ({email}) žádá o obnovu hesla, ale nemá žádné jiné spárované zařízení — zavolejte mu a vydejte kód v Nastavení → Admin → Členové.",
            category: NotificationCategory.System,
            priority: NotificationPriority.Normal);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    /// <summary>
    /// This device (or another of the same person's) is a push target for a password-reset code the person just
    /// requested on some device (2026-12-26) — raised from <c>App.xaml.cs</c>'s <c>IMessageTransport.PasswordResetCodeReceived</c>
    /// subscription, which runs for the app's whole lifetime regardless of which profile (if any) is currently open.
    /// The code is shown in plain text on purpose (see <c>WireFrame.PasswordResetCode</c>'s remarks) — reading it off
    /// this device's own notification/lock screen is the whole point, replacing the old phone call to the admin.
    /// Important priority: this is exactly the kind of thing a person is actively waiting to see.
    /// </summary>
    public static Task PublishPasswordResetCodeAsync(
        INotificationRepository notificationRepository,
        string profileName,
        string code,
        DateTimeOffset expiresAtUtc,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var formattedCode = code.Length == 8 ? $"{code[..4]} {code[4..]}" : code;
        var notification = new Notification(
            title: "Obnova hesla",
            body: $"Kód pro {profileName}: {formattedCode} — platí do {expiresAtUtc.LocalDateTime:H:mm}.",
            category: NotificationCategory.System,
            priority: NotificationPriority.Important);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    /// <summary>A notice-board message from an Admin/Modifier (2026-09-24) — surfaced on the Nástěnka like everything else. Important priority: a board post is a deliberate broadcast to the whole team and is meant to stand out, unlike routine System notifications.</summary>
    public static Task PublishBoardMessageAsync(
        INotificationRepository notificationRepository,
        string author,
        string text,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var notification = new Notification(
            title: string.IsNullOrWhiteSpace(author) ? "Nástěnka" : $"Nástěnka — {author}",
            body: Truncate(text),
            category: NotificationCategory.System,
            priority: NotificationPriority.Important);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    /// <summary>
    /// This device's own background update download finished (2026-10-19, user's own ask: "pokud je
    /// na wifi rovnou stahni v pozadi aktualizaci a po stazeni posli jednorazove upozorneni" — every
    /// user, not just the admin, so unlike <see cref="PublishSystemWarningAsync"/> this is never
    /// role-gated). One per version — see <c>App.RunBackgroundUpdateCheckAsync</c>'s own
    /// "already handled this version code" guard for why this itself is never called twice for the
    /// same version.
    /// </summary>
    public static Task PublishUpdateReadyAsync(
        INotificationRepository notificationRepository,
        string versionName,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var notification = new Notification(
            title: "Aktualizace stažena",
            body: $"Verze {versionName} je stažená a připravená — otevřete Nastavení a dokončete instalaci.",
            category: NotificationCategory.System,
            priority: NotificationPriority.Normal);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    /// <summary>
    /// This device's own annotation (CMS_PLAN.md, phase 5) was decided by a moderator — incorporated,
    /// declined or kept. No cross-device push exists, so the author's own device notices this itself
    /// via a background poll (<c>App.RunBackgroundCmsAnnotationCheckAsync</c>), the same shape as
    /// <see cref="PublishScheduleChangeAsync"/>.
    /// </summary>
    public static Task PublishCmsAnnotationModeratedAsync(
        INotificationRepository notificationRepository,
        string documentTitle,
        string decision,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var verb = decision switch
        {
            "incorporated" => "začleněna do dokumentu",
            "declined" => "zamítnuta",
            _ => "ponechána jako komentář",
        };
        var notification = new Notification(
            title: "Poznámka vyřízena",
            body: $"Vaše poznámka k „{documentTitle}“ byla {verb}.",
            category: NotificationCategory.Library,
            priority: NotificationPriority.Normal);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    /// <summary>The Opicentrum sync changed the user's own schedule (2026-09-26) — tapping it opens the Rozpis. Important when a change falls within the coming week.</summary>
    public static Task PublishScheduleChangeAsync(
        INotificationRepository notificationRepository,
        string title,
        string body,
        bool isImportant,
        INativeNotificationService? nativeNotificationService = null,
        CancellationToken ct = default)
    {
        var notification = new Notification(
            title: title,
            body: body,
            category: NotificationCategory.Schedule,
            priority: isImportant ? NotificationPriority.Important : NotificationPriority.Normal);
        return TryAddAsync(notificationRepository, notification, nativeNotificationService, ct);
    }

    private static async Task TryAddAsync(INotificationRepository notificationRepository, Notification notification, INativeNotificationService? nativeNotificationService, CancellationToken ct)
    {
        try
        {
            await notificationRepository.AddAsync(notification, ct);
        }
        catch
        {
            // Best-effort — see class-level remarks.
            return;
        }

        try
        {
            nativeNotificationService?.ShowNotification(notification.Id, notification.Title, notification.Body, notification.IsImportant);
        }
        catch
        {
            // Best-effort — the Notification Hub row above is already safely persisted either way.
        }
    }

    private static string Truncate(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var singleLine = text.ReplaceLineEndings(" ");
        return singleLine.Length <= PreviewMaxLength ? singleLine : singleLine[..PreviewMaxLength] + "…";
    }
}
