using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ValuPro.Application.Auth;
using ValuPro.Application.Common;
using ValuPro.Application.Settings;
using ValuPro.Application.Users;
using ValuPro.Domain.Banks;
using ValuPro.Infrastructure.Identity;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Auth;

public sealed class AuthService(
    UserManager<AppUser> users,
    AppDbContext db,
    UserAccessCache accessCache,
    JwtTokenService tokens,
    RefreshTokenStore refreshTokens,
    IDataProtectionProvider protection,
    IEmailSender email,
    IConfiguration config,
    TimeProvider clock,
    ILogger<AuthService> log) : IAuthService
{
    /// <summary>How long the authenticator-code step may follow the password step.</summary>
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);

    private ITimeLimitedDataProtector Challenges =>
        protection.CreateProtector("ValuPro.Auth.TwoFactorChallenge.v1").ToTimeLimitedDataProtector();

    public async Task<AuthResult> LoginAsync(LoginRequest request, ClientInfo client, CancellationToken ct = default)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is null || !user.CanSignIn) return AuthResult.Failed;
        if (await users.IsLockedOutAsync(user)) return AuthResult.Failed;

        if (!await users.CheckPasswordAsync(user, request.Password))
        {
            await users.AccessFailedAsync(user);
            return AuthResult.Failed;
        }

        if (user.TwoFactorEnabled)
        {
            // Proves the password step passed, for a few minutes; a stamp change (password reset, 2FA reset) voids it.
            var challenge = Challenges.Protect($"{user.Id:N}|{user.SecurityStamp}", ChallengeLifetime);
            return new AuthResult(AuthStatus.TwoFactorRequired, Challenge: challenge);
        }

        return await CompleteSignInAsync(user, client, ct);
    }

    public async Task<AuthResult> LoginTwoFactorAsync(TwoFactorLoginRequest request, ClientInfo client, CancellationToken ct = default)
    {
        string payload;
        try { payload = Challenges.Unprotect(request.Challenge); }
        catch (CryptographicException) { return AuthResult.Failed; }

        var parts = payload.Split('|', 2);
        if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out var userId)) return AuthResult.Failed;

        var user = await FindUserAsync(userId, ct);
        if (user is null || !user.CanSignIn || !user.TwoFactorEnabled || user.SecurityStamp != parts[1]) return AuthResult.Failed;
        if (await users.IsLockedOutAsync(user)) return AuthResult.Failed;

        if (!await CheckSecondFactorAsync(user, request.Code))
        {
            await users.AccessFailedAsync(user);
            return AuthResult.Failed;
        }

        return await CompleteSignInAsync(user, client, ct);
    }

    public async Task<AuthResult> RefreshAsync(string refreshToken, ClientInfo client, CancellationToken ct = default)
    {
        var found = await refreshTokens.FindAsync(refreshToken, ct);
        if (found is not { Usable: true }) return AuthResult.Failed;

        var user = await FindUserAsync(found.Token.UserId, ct);
        if (user is null || !user.CanSignIn || user.SecurityStamp != found.Token.SecurityStamp)
        {
            await refreshTokens.RevokeFamilyAsync(found.Token.FamilyId, RefreshTokenStore.Invalid, ct);
            return AuthResult.Failed;
        }

        var refresh = await refreshTokens.RotateAsync(found.Token, user, client, ct);
        return new AuthResult(AuthStatus.SignedIn, await SessionAsync(user, refresh, ct));
    }

    public async Task LogoutAsync(string? refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(refreshToken)) return;
        if (await refreshTokens.FindAsync(refreshToken, ct) is { } found)
            await refreshTokens.RevokeFamilyAsync(found.Token.FamilyId, RefreshTokenStore.SignedOut, ct);
    }

    public async Task<Session?> ReissueAsync(Guid userId, string? currentRefreshToken, ClientInfo client, CancellationToken ct = default)
    {
        var user = await FindUserAsync(userId, ct);
        if (user is null || !user.CanSignIn) return null;

        DateTimeOffset? startedAt = null;
        if (!string.IsNullOrEmpty(currentRefreshToken) && await refreshTokens.FindAsync(currentRefreshToken, ct) is { } found &&
            found.Token.UserId == userId)
        {
            startedAt = found.Token.FamilyStartedAt;
            await refreshTokens.RevokeFamilyAsync(found.Token.FamilyId, RefreshTokenStore.Replaced, ct);
        }

        var refresh = await refreshTokens.StartAsync(user, client, ct, startedAt);
        return await SessionAsync(user, refresh, ct);
    }

    public async Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await FindUserAsync(userId, ct);
        return user is null || !user.CanSignIn ? null : await BuildProfileAsync(user, ct);
    }

    public async Task<Result<Session>> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, ClientInfo client,
        CancellationToken ct = default)
    {
        var user = await FindUserAsync(userId, ct);
        if (user is null || !user.CanSignIn) return Error.NotFound("User not found.");

        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            var mismatch = result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.PasswordMismatch));
            return mismatch
                ? Error.Validation("Current password is incorrect.", "currentPassword")
                : Error.Validation(string.Join(" ", result.Errors.Select(e => e.Description)), "newPassword");
        }

        user.MustChangePassword = false;
        await users.UpdateAsync(user); // ChangePasswordAsync already rotated the security stamp

        await refreshTokens.RevokeAllAsync(user.Id, RefreshTokenStore.Replaced, ct);
        var refresh = await refreshTokens.StartAsync(user, client, ct);
        return await SessionAsync(user, refresh, ct);
    }

    public async Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null || !user.CanSignIn || string.IsNullOrEmpty(user.Email)) return;

        var webUrl = config["App:WebUrl"]?.TrimEnd('/');
        if (string.IsNullOrEmpty(webUrl))
        {
            log.LogWarning("Password reset asked for but App:WebUrl is not set, so no link can be emailed.");
            return;
        }

        try
        {
            if (!await email.IsReadyAsync(ct))
            {
                log.LogWarning("Password reset asked for but email is not set up (Settings → Email & SMS).");
                return;
            }

            var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(user)));
            var link = $"{webUrl}/reset-password?email={Uri.EscapeDataString(user.Email)}&token={token}";
            var name = WebUtility.HtmlEncode(user.FullName.Split(' ', 2)[0]);
            var href = WebUtility.HtmlEncode(link);
            var html = $"""
                <div style="font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1f2937;max-width:520px">
                  <p>Hello {name},</p>
                  <p>Someone (hopefully you) asked to reset your ValuPro password. Choose a new one with this link. It works once, for 2 hours.</p>
                  <p style="margin:24px 0"><a href="{href}" style="background:#2b50c4;color:#fff;padding:10px 18px;border-radius:8px;text-decoration:none;font-weight:600">Choose a new password</a></p>
                  <p style="color:#6b7280;font-size:12.5px">If you didn't ask for this, ignore this email: your password stays the same.</p>
                </div>
                """;
            await email.SendAsync(new EmailMessage([user.Email], [], "Reset your ValuPro password", html), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Could not email a password reset link to user {UserId}.", user.Id);
        }
    }

    public async Task<Result<bool>> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default)
    {
        var invalid = Error.Validation("This reset link is invalid or has expired. Ask for a new one.", "token");

        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null || !user.CanSignIn) return invalid;

        string token;
        try { token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(request.Token)); }
        catch (FormatException) { return invalid; }

        var result = await users.ResetPasswordAsync(user, token, request.NewPassword); // rotates the security stamp
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken))
                ? invalid
                : Error.Validation(string.Join(" ", result.Errors.Select(e => e.Description)), "newPassword");
        }

        user.MustChangePassword = false;
        await users.UpdateAsync(user);
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        await refreshTokens.RevokeAllAsync(user.Id, RefreshTokenStore.Replaced, ct);
        accessCache.Invalidate(user.Id);
        return true;
    }

    private async Task<AuthResult> CompleteSignInAsync(AppUser user, ClientInfo client, CancellationToken ct)
    {
        await users.ResetAccessFailedCountAsync(user);
        user.LastLoginAt = clock.GetUtcNow();
        await users.UpdateAsync(user);

        var refresh = await refreshTokens.StartAsync(user, client, ct);
        return new AuthResult(AuthStatus.SignedIn, await SessionAsync(user, refresh, ct));
    }

    /// <summary>A 6-digit authenticator code, or one of the recovery codes (each works once).</summary>
    private async Task<bool> CheckSecondFactorAsync(AppUser user, string code)
    {
        var clean = new string(code.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (clean.Length == 6 && clean.All(char.IsAsciiDigit))
            return await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, clean);

        var recovery = clean.ToUpperInvariant();
        if (recovery.Length == 10 && !recovery.Contains('-')) recovery = $"{recovery[..5]}-{recovery[5..]}";
        return (await users.RedeemTwoFactorRecoveryCodeAsync(user, recovery)).Succeeded;
    }

    /// <summary>By id across firms: refresh and the 2FA step run before the request has a signed-in user (and tenant).</summary>
    private Task<AppUser?> FindUserAsync(Guid id, CancellationToken ct) =>
        db.Users.IgnoreQueryFilters([AppDbContext.TenantFilter]).FirstOrDefaultAsync(u => u.Id == id, ct);

    private async Task<Session> SessionAsync(AppUser user, IssuedRefreshToken refresh, CancellationToken ct)
    {
        var profile = await BuildProfileAsync(user, ct);
        var (token, expires) = tokens.CreateAccessToken(user, profile.Roles, profile.Permissions);
        return new Session(new LoginResponse(token, expires, profile), refresh);
    }

    private async Task<UserProfile> BuildProfileAsync(AppUser user, CancellationToken ct)
    {
        accessCache.Invalidate(user.Id);
        var access = await accessCache.GetAsync(user.Id, db, ct);

        var tenantName = await db.Tenants
            .Where(t => t.Id == user.TenantId)
            .Select(t => t.Name)
            .FirstOrDefaultAsync(ct) ?? "";

        PortalBank? bank = null;
        if (user.BankId is { } bankId)
        {
            var b = await db.Set<Bank>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking()
                .Where(x => x.Id == bankId).Select(x => new { x.Name, x.ShortCode, x.BrandColor }).FirstOrDefaultAsync(ct);
            var branch = user.BranchId is { } br
                ? await db.Set<BankBranch>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking()
                    .Where(x => x.Id == br).Select(x => x.Name).FirstOrDefaultAsync(ct)
                : null;
            bank = new PortalBank(bankId, b?.Name ?? "Bank", b?.ShortCode ?? "", b?.BrandColor ?? "#8a94a6", user.BranchId, branch);
        }

        return new UserProfile(user.Id, user.Email ?? "", user.FullName, user.RegistrationNo,
            user.TenantId, tenantName, access?.Roles ?? [], access?.Permissions ?? [], user.MustChangePassword, bank,
            user.TwoFactorEnabled, access?.MustSetUpTwoFactor ?? false);
    }
}
