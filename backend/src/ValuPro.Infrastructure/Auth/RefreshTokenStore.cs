using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ValuPro.Application.Auth;
using ValuPro.Infrastructure.Identity;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Auth;

/// <summary>
/// Issues, rotates and revokes refresh tokens. A token is 32 random bytes (base64url); only its SHA-256 hash is stored.
/// </summary>
public sealed class RefreshTokenStore(AppDbContext db, IOptions<JwtOptions> options, TimeProvider clock, ILogger<RefreshTokenStore> log)
{
    /// <summary>Two tabs may refresh with the same cookie at once; the slower one may still use it this long after it was replaced.</summary>
    public static readonly TimeSpan ReuseGrace = TimeSpan.FromSeconds(30);

    public const string Rotated = "rotated";
    public const string Reused = "reused";
    public const string SignedOut = "signed-out";
    public const string Invalid = "invalid";
    public const string Replaced = "replaced";

    public sealed record Lookup(RefreshToken Token, bool Usable);

    /// <summary>A new session (token family) for a user who just proved who they are.</summary>
    /// <param name="startedAt">To carry an existing session's start (and so its end) over to the new one.</param>
    public async Task<IssuedRefreshToken> StartAsync(AppUser user, ClientInfo client, CancellationToken ct, DateTimeOffset? startedAt = null)
    {
        var now = clock.GetUtcNow();
        await PruneAsync(user.Id, now, ct);
        var (row, raw) = New(user, Guid.CreateVersion7(), startedAt ?? now, now, client);
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return new IssuedRefreshToken(raw, row.ExpiresAt);
    }

    /// <summary>
    /// Checks a presented token. Null when unknown. A replaced token presented again outside the grace period is
    /// treated as stolen: its whole family is revoked.
    /// </summary>
    public async Task<Lookup?> FindAsync(string raw, CancellationToken ct)
    {
        var hash = Hash(raw);
        var row = await db.Set<RefreshToken>().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (row is null) return null;

        var now = clock.GetUtcNow();
        if (row.RevokedAt is { } revokedAt)
        {
            var inGrace = row.RevokedReason == Rotated && now - revokedAt <= ReuseGrace;
            if (!inGrace)
            {
                if (row.RevokedReason == Rotated)
                {
                    log.LogWarning("Refresh token reused after rotation for user {UserId}; ending that session.", row.UserId);
                    await RevokeFamilyAsync(row.FamilyId, Reused, ct);
                }
                return new Lookup(row, false);
            }
        }

        var max = row.FamilyStartedAt.AddDays(options.Value.SessionMaxDays);
        return new Lookup(row, row.ExpiresAt > now && max > now);
    }

    /// <summary>Replaces <paramref name="current"/> with a new token in the same family.</summary>
    public async Task<IssuedRefreshToken> RotateAsync(RefreshToken current, AppUser user, ClientInfo client, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (row, raw) = New(user, current.FamilyId, current.FamilyStartedAt, now, client);
        db.Add(row);
        if (current.RevokedAt is null)
        {
            current.RevokedAt = now;
            current.RevokedReason = Rotated;
            current.ReplacedById = row.Id;
        }
        await db.SaveChangesAsync(ct);
        return new IssuedRefreshToken(raw, row.ExpiresAt);
    }

    public async Task RevokeFamilyAsync(Guid familyId, string reason, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var live = await db.Set<RefreshToken>().Where(t => t.FamilyId == familyId && t.RevokedAt == null).ToListAsync(ct);
        foreach (var t in live) { t.RevokedAt = now; t.RevokedReason = reason; }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ends every session of a user (password changed or reset).</summary>
    public async Task RevokeAllAsync(Guid userId, string reason, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var live = await db.Set<RefreshToken>().Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync(ct);
        foreach (var t in live) { t.RevokedAt = now; t.RevokedReason = reason; }
        await db.SaveChangesAsync(ct);
    }

    public static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private (RefreshToken Row, string Raw) New(AppUser user, Guid family, DateTimeOffset familyStarted, DateTimeOffset now, ClientInfo client)
    {
        var o = options.Value;
        var raw = Base64Url(RandomNumberGenerator.GetBytes(32));
        var expires = now.AddDays(o.RefreshTokenDays);
        var max = familyStarted.AddDays(o.SessionMaxDays);
        var row = new RefreshToken
        {
            UserId = user.Id,
            TokenHash = Hash(raw),
            FamilyId = family,
            FamilyStartedAt = familyStarted,
            CreatedAt = now,
            ExpiresAt = expires < max ? expires : max,
            SecurityStamp = user.SecurityStamp ?? "",
            UserAgent = Cut(client.UserAgent, 256),
            IpAddress = Cut(client.IpAddress, 64),
        };
        return (row, raw);
    }

    /// <summary>Old rows are only useful for spotting reuse; drop them a week after they stopped working.</summary>
    private async Task PruneAsync(Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now.AddDays(-7);
        var old = await db.Set<RefreshToken>()
            .Where(t => t.UserId == userId && (t.ExpiresAt < cutoff || (t.RevokedAt != null && t.RevokedAt < cutoff)))
            .ToListAsync(ct);
        if (old.Count > 0) db.RemoveRange(old);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
