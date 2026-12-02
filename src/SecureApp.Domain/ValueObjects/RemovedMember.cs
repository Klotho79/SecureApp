using SecureApp.Domain.Enums;

namespace SecureApp.Domain.ValueObjects;

/// <summary>A person whose last device was deregistered (2026-11-23, Verze B) — enough to invite them back with the same name, e-mail and role.</summary>
public sealed record RemovedMember(long Id, string DisplayName, string? Email, Role? Role, DateTimeOffset RemovedAtUtc);
