namespace SecureApp.Domain.ValueObjects;

/// <summary>
/// Outcome of <see cref="Interfaces.Services.IOpicentrumSyncService.AssignRoboticOperativaAsync"/> —
/// same explicit-status-enum shape as <see cref="OpicentrumMoveStatus"/>. <see cref="NoEditAccess"/> is
/// its own status (not folded into <see cref="Failed"/>) because it means "this device's Opicentrum
/// account cannot name-assign on this page" — an expected, silent, non-error outcome for an account
/// without edit rights there, never something to surface to the user as a problem.
/// </summary>
public enum OpicentrumAfternoonAssignStatus
{
    Success,
    LoginFailed,
    DateNotFound,
    NoEditAccess,
    PersonNotFound,
    NotConfirmed,
    Failed
}

public sealed record OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus Status, string? ErrorMessage);
