namespace ValuPro.Infrastructure.Identity;

/// <summary>
/// One link in a sign-in session's chain of refresh tokens. Only a SHA-256 hash of the token is kept. Each use
/// replaces the token with a new one in the same family; presenting a replaced token again (after a short grace
/// for tabs refreshing at once) means it was copied, so the whole family is revoked.
/// </summary>
public sealed class RefreshToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public required string TokenHash { get; set; }

    /// <summary>Every token of one sign-in shares this, so a sign-out or a detected copy ends them all.</summary>
    public Guid FamilyId { get; set; }
    /// <summary>When the user signed in with their password; the session ends a fixed time after this however active it is.</summary>
    public DateTimeOffset FamilyStartedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedReason { get; set; }
    public Guid? ReplacedById { get; set; }

    /// <summary>The user's security stamp when issued: a password change, reset or 2FA change ends the session.</summary>
    public required string SecurityStamp { get; set; }

    public string? UserAgent { get; set; }
    public string? IpAddress { get; set; }
}
