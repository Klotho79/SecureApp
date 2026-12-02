using SecureApp.Domain.Enums;

namespace SecureApp.Domain.Interfaces.Services;

/// <summary>
/// Person invitations (2026-11-21, user's own ask: "jednoduché předání appky a vytvoření účtu"). An Admin names a person
/// + e-mail + role and gets a token the app turns into a link/QR; the invited person opens it, installs the app, and
/// their first activation request carries the token — the relay then approves it on the spot (no admin click). The
/// token is valid once, only for that e-mail, and only for a limited time.
/// </summary>
public interface IPersonInviteService
{
    /// <summary>Admin only (the relay answers 401 for anyone else). A new member is never Admin.</summary>
    Task<PersonInviteCreated> CreateAsync(string displayName, string email, Role role, CancellationToken ct = default);

    /// <summary>Public read of a still-valid invitation (never consumes it) so the app can prefill name + e-mail. Null when unknown, used or expired.</summary>
    Task<PersonInviteInfo?> PeekAsync(string token, CancellationToken ct = default);

    /// <summary>Admin only: invitations that were made but not used yet and have not expired.</summary>
    Task<IReadOnlyList<OpenPersonInvite>> ListOpenAsync(CancellationToken ct = default);

    /// <summary>Admin only: withdraws an open invitation — its link stops working at once.</summary>
    Task RevokeAsync(string inviteId, CancellationToken ct = default);
}

public sealed record OpenPersonInvite(string Id, string DisplayName, string Email, Role Role, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc);

public sealed record PersonInviteCreated(string Token, DateTimeOffset ExpiresAtUtc);

public sealed record PersonInviteInfo(string DisplayName, string Email, DateTimeOffset ExpiresAtUtc);
