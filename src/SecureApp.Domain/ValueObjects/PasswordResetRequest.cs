namespace SecureApp.Domain.ValueObjects;

/// <summary>
/// A member who forgot the password of their PC profile / account (2026-12-20). The admin identifies the person (phone call),
/// then issues a one-time <see cref="PasswordResetCode"/> and dictates it. <see cref="CodeIssued"/> = a code was already given
/// (it can be replaced by a new one).
/// </summary>
/// <param name="PushDelivered">True if the relay had at least one device to auto-push the code to (2026-12-26) — see <c>RelayDatabase.GetDeviceIdsForEmail</c>. Not a delivery receipt, just "there was somewhere to send it".</param>
public sealed record PasswordResetRequest(Guid Id, string Email, string ProfileName, DateTimeOffset CreatedAtUtc, bool CodeIssued, bool PushDelivered);

/// <summary>A freshly issued one-time code — shown to the admin once, the relay keeps only its hash.</summary>
public sealed record PasswordResetCode(string Code, DateTimeOffset ExpiresAtUtc);
