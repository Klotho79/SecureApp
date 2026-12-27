using SecureApp.Domain.Enums;
using SecureApp.Domain.ValueObjects;

namespace SecureApp.Domain.Interfaces.Services;

// See RequestActivationAsync/PollActivationAsync's own remarks below for the 2026-09-06 activation
// flow this file adds — it deliberately sits on IMessageTransport rather than a new interface, the
// same way RegisterAsync (the flow it replaces) already did: both are one-time provisioning steps
// for this device's relay identity, not ongoing messaging.

/// <summary>
/// Client-side abstraction over the (not-yet-built) message relay transport. Deliberately
/// WAN-capable — <see cref="ConnectAsync"/> takes a full <see cref="Uri"/>, not a bare LAN
/// host/port, so a future implementation can target a relay over VPN/DDNS/port-forward as easily
/// as a bare LAN address (see DEVELOPMENT_PLAN.md's Milestone 5 note). No implementation exists
/// yet in this pass — not registered in DI anywhere, same as <c>ISecureVaultKeyStore</c>/
/// <c>IDocumentRenderingService</c> before their Presentation-layer implementations existed.
///
/// Automatic + manual endpoint: future Presentation startup code reads
/// <c>ITransportSettingsRepository.GetAsync()</c> and, if
/// <c>TransportEndpointConfiguration.IsAutoConnectEnabled</c>, calls <see cref="ConnectAsync"/>
/// automatically; the user can change the endpoint manually at any time (future Settings UI →
/// <c>ITransportSettingsRepository.SaveAsync</c>), which the next automatic connect then picks up.
/// </summary>
public interface IMessageTransport
{
    bool IsConnected { get; }

    /// <summary>One-time provisioning: exchanges an invite code (issued out-of-band by the relay's admin) for this device's persistent relay identity + bearer secret. Superseded in the app's own UI by <see cref="RequestActivationAsync"/>/<see cref="PollActivationAsync"/> below (2026-09-06) — kept here (and on the relay) as a working, just-unused-by-the-app path, not removed.</summary>
    Task RegisterAsync(Uri endpoint, string inviteCode, string displayName, CancellationToken ct = default);

    /// <summary>
    /// Requests activation of this device — name + email plus a short fingerprint of this device's
    /// own chat-identity public key. The relay auto-approves on receipt (2026-09-19, the user's own
    /// call: the install link is the only real gate now — see <c>Program.cs</c>'s <c>/activation/request</c>
    /// remarks), so this is effectively synchronous in practice, but the caller still needs the
    /// returned request id to pass into <see cref="PollActivationAsync"/> to actually pick up the
    /// resulting device credential. The caller is responsible for persisting that id
    /// (<c>TransportEndpointConfiguration.SetPendingActivationRequest</c>) so a relaunch mid-flight
    /// can resume polling instead of losing track of it.
    /// </summary>
    /// <remarks>
    /// <paramref name="inviteToken"/> (2026-11-21, person invitations — <see cref="IPersonInviteService"/>): the token from an
    /// admin's invitation link. A token issued for exactly this e-mail makes the relay approve the request on the spot;
    /// null (every older caller) keeps the previous behaviour. A relay that predates invitations simply ignores the field.
    /// <para>
    /// <paramref name="accountProof"/> (2026-11-22, Verze B): proof that the caller knows the account password — what the relay
    /// needs before it approves a further device of an already-known e-mail without an admin. Null leaves such a request
    /// pending for an admin. Older relays ignore it.
    /// </para>
    /// </remarks>
    Task<Guid> RequestActivationAsync(Uri endpoint, string displayName, string email, string? inviteToken = null, string? accountProof = null, CancellationToken ct = default);

    /// <summary>
    /// Checks one activation request's status. On <see cref="ActivationRequestStatus.Approved"/>,
    /// this completes registration transparently (stores the device secret in the vault, assigns
    /// the device id — the same tail <see cref="RegisterAsync"/> already runs) before returning, so
    /// the caller just needs to keep polling until the result isn't <see cref="ActivationRequestStatus.Pending"/>
    /// and then stop. Safe to call repeatedly after approval (idempotent — see the relay's own
    /// remarks on <c>/activation/status</c>).
    /// </summary>
    Task<ActivationRequestStatus> PollActivationAsync(Uri endpoint, Guid requestId, CancellationToken ct = default);

    Task ConnectAsync(Uri endpoint, CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);

    /// <summary>
    /// Erases the stored device credentials (vault secret + DB assignment) so the device can
    /// re-register. Called automatically by the connection supervisor when
    /// <see cref="ConnectAsync"/> throws <c>RelayUnauthorizedException</c> — the relay has rejected
    /// the stored credentials, meaning registration was deleted or rotated externally.
    /// </summary>
    Task ClearCredentialsAsync(CancellationToken ct = default);

    /// <summary>
    /// Instantly self-registers this device with the relay (no invite code, no admin approval) and
    /// stores the resulting credentials — same tail as <see cref="RegisterAsync"/>. Only works over
    /// WireGuard/LAN (the relay's own trust boundary); used exclusively by the silent re-registration
    /// path when <see cref="ConnectAsync"/> throws <c>RelayUnauthorizedException</c>.
    /// </summary>
    Task SelfRegisterAsync(Uri endpoint, string displayName, CancellationToken ct = default);

    /// <summary>
    /// Makes sure this device holds a relay recovery token (the credential <see cref="SelfRegisterAsync"/> presents).
    /// Devices registered before tokens existed fetch one here while their own credentials still work; a no-op
    /// when a token is already stored or the device is not registered.
    /// </summary>
    Task EnsureRecoveryTokenAsync(Uri endpoint, CancellationToken ct = default);

    Task SendEnvelopeAsync(MessageEnvelope envelope, CancellationToken ct = default);

    /// <summary>
    /// Delivers a pairing invite (the same blob a manual copy/paste or QR scan would otherwise
    /// carry — see <c>ContactCardCodec.Encode(ChatInviteBlob)</c>) directly over this already-open
    /// connection, so a peer who's online never needs the manual round-trip at all. Best-effort by
    /// design (throws if not connected, same as <see cref="SendEnvelopeAsync"/>) — the manual
    /// QR/copy-paste path this replaces for the common case stays fully functional as the fallback.
    /// </summary>
    Task SendPairingInviteAsync(Guid recipientRelayDeviceId, string inviteBlob, CancellationToken ct = default);

    /// <summary>
    /// Delivers a group-invite snapshot (2026-09-07) — the same blob a group's creation, a
    /// membership change, or a rename produces (see <c>GroupChat</c>/<c>IGroupMemberRepository.ReplaceAllAsync</c>'s
    /// own remarks: always a full membership list, never an incremental diff) directly to one
    /// member over an already-open connection. Mirrors <see cref="SendPairingInviteAsync"/> exactly
    /// (same best-effort-if-connected contract) — kept as a separate method/frame type rather than
    /// overloading that one, since a group invite has no single peer relay device id it's
    /// "about" the way a pairing invite does; the caller sends one call per member.
    /// </summary>
    Task SendGroupInviteAsync(Guid recipientRelayDeviceId, string groupInviteBlob, CancellationToken ct = default);

    event EventHandler<MessageEnvelope>? EnvelopeReceived;

    /// <summary>Raised when a pairing invite arrives via <see cref="SendPairingInviteAsync"/> from the other side — the raw blob, ready for <c>ContactCardCodec.Decode&lt;ChatInviteBlob&gt;</c> exactly like a manually pasted/scanned one.</summary>
    event EventHandler<string>? PairingInviteReceived;

    /// <summary>
    /// Awaitable alternative to <see cref="PairingInviteReceived"/> (2026-10-23). When set, the receive
    /// loop awaits it and reads the NEXT frame only afterwards. The relay delivers a pairing invite and
    /// the messages queued behind it back to back; with a fire-and-forget event the loop raced ahead and
    /// looked up the session for those messages while the invite was still being accepted — no session
    /// yet, so they were dropped and only a later resend could bring them back. Awaited, the session
    /// exists by the time the first message after the invite is correlated.
    /// </summary>
    Func<string, Task>? PairingInviteProcessor { get; set; }

    /// <summary>Raised when a group-invite snapshot arrives via <see cref="SendGroupInviteAsync"/> — the raw blob, ready for <c>ContactCardCodec.Decode&lt;GroupInviteBlob&gt;</c>.</summary>
    event EventHandler<string>? GroupInviteReceived;

    /// <summary>Raised when the relay reports that a shared Opicentrum board snapshot ("roster" or "volno") was replaced by another device (2026-10-24) — the name only; the subscriber re-fetches the snapshot itself.</summary>
    event EventHandler<string>? BoardChanged;

    /// <summary>Raised when the relay reports a new message in an unencrypted chat (2026-11-21) — the chat id only; the subscriber re-fetches over HTTP (<see cref="IPlainChatService"/>). Also raised for the sender's other devices.</summary>
    event EventHandler<Guid>? PlainChatChanged;

    /// <summary>Raised when the relay says an admin published an announcement (2026-11-28) — no payload; the subscriber re-fetches <see cref="IAnnouncementService.GetPendingAsync"/>. Older clients ignore the unknown frame type.</summary>
    event EventHandler? AnnouncementsChanged;

    /// <summary>Raised when the relay says the duty roster ("Kalendář služeb") changed (2026-12-02) — no payload; the subscriber re-fetches over HTTP. Older clients ignore the unknown frame type.</summary>
    event EventHandler? DutyChanged;

    /// <summary>Raised when the relay pushes a one-time password-reset code to this device (2026-12-26) — see <see cref="SecureApp.Domain.ValueObjects.WireFrame.PasswordResetCode"/>'s own remarks for why the code travels in plain text.</summary>
    event EventHandler<SecureApp.Domain.ValueObjects.PasswordResetCodeReceivedEventArgs>? PasswordResetCodeReceived;

    event EventHandler<TransportConnectionState>? ConnectionStateChanged;
}
