using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QRCoder;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Auth;
using ValuPro.Application.Common;
using ValuPro.Domain.Security;
using ValuPro.Infrastructure.Identity;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Auth;

/// <summary>Authenticator-app (TOTP) two-factor sign-in, on ASP.NET Identity's authenticator provider.</summary>
public sealed class TwoFactorService(
    UserManager<AppUser> users,
    AppDbContext db,
    UserAccessCache accessCache,
    RefreshTokenStore refreshTokens,
    ICurrentUser currentUser,
    IOptions<SecurityOptions> security) : ITwoFactorService
{
    private const string Issuer = "ValuPro";
    private const int RecoveryCodeCount = 10;

    public async Task<TwoFactorStatus> GetStatusAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await FindAsync(userId, ct);
        if (user is null) return new TwoFactorStatus(false, false, 0);
        return new TwoFactorStatus(user.TwoFactorEnabled, await IsRequiredAsync(user),
            user.TwoFactorEnabled ? await users.CountRecoveryCodesAsync(user) : 0);
    }

    public async Task<Result<TwoFactorSetup>> BeginSetupAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await FindAsync(userId, ct);
        if (user is null) return Error.NotFound("User not found.");
        if (user.TwoFactorEnabled)
            return Error.Conflict("Two-factor sign-in is already on. Turn it off first to move it to another phone.");

        await users.ResetAuthenticatorKeyAsync(user); // also rotates the security stamp
        accessCache.Invalidate(user.Id);
        var key = await users.GetAuthenticatorKeyAsync(user) ?? "";

        var account = Uri.EscapeDataString(user.Email ?? user.FullName);
        var uri = $"otpauth://totp/{Uri.EscapeDataString(Issuer)}:{account}?secret={key}&issuer={Uri.EscapeDataString(Issuer)}&digits=6";

        using var data = QRCodeGenerator.GenerateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(6);
        return new TwoFactorSetup(Group(key), uri, "data:image/png;base64," + Convert.ToBase64String(png));
    }

    public async Task<Result<RecoveryCodes>> EnableAsync(Guid userId, string code, CancellationToken ct = default)
    {
        var user = await FindAsync(userId, ct);
        if (user is null) return Error.NotFound("User not found.");
        if (user.TwoFactorEnabled) return Error.Conflict("Two-factor sign-in is already on.");
        if (string.IsNullOrEmpty(await users.GetAuthenticatorKeyAsync(user)))
            return Error.Validation("Start the setup again to get a QR code.", "code");
        if (!await VerifyCodeAsync(user, code))
            return Error.Validation("That code didn't match. Check the phone's time is set automatically and try the newest code.", "code");

        await users.SetTwoFactorEnabledAsync(user, true); // rotates the security stamp: other sessions end
        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount);
        await refreshTokens.RevokeAllAsync(user.Id, RefreshTokenStore.Replaced, ct);
        accessCache.Invalidate(user.Id);
        return new RecoveryCodes([.. codes ?? []]);
    }

    public async Task<Result<bool>> DisableAsync(Guid userId, string password, CancellationToken ct = default)
    {
        var user = await FindAsync(userId, ct);
        if (user is null) return Error.NotFound("User not found.");
        if (!user.TwoFactorEnabled) return true;
        if (await IsRequiredAsync(user)) return Error.Forbidden("Admins must keep two-factor sign-in on.");
        if (!await users.CheckPasswordAsync(user, password))
            return Error.Validation("Password is incorrect.", "password");

        await TurnOffAsync(user, ct);
        return true;
    }

    public async Task<Result<RecoveryCodes>> NewRecoveryCodesAsync(Guid userId, string code, CancellationToken ct = default)
    {
        var user = await FindAsync(userId, ct);
        if (user is null) return Error.NotFound("User not found.");
        if (!user.TwoFactorEnabled) return Error.Conflict("Two-factor sign-in is off.");
        if (!await VerifyCodeAsync(user, code))
            return Error.Validation("That code didn't match. Try the newest code from your app.", "code");

        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount);
        return new RecoveryCodes([.. codes ?? []]);
    }

    public async Task<Result<bool>> ResetForUserAsync(Guid userId, CancellationToken ct = default)
    {
        if (currentUser.UserId == userId)
            return Error.Forbidden("Turn your own two-factor sign-in off under My account.");

        // Tenant-filtered on purpose: an admin can only reset users of their own firm.
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return Error.NotFound("User not found.");
        if (!user.TwoFactorEnabled) return true;

        await TurnOffAsync(user, ct);
        return true;
    }

    private async Task TurnOffAsync(AppUser user, CancellationToken ct)
    {
        await users.SetTwoFactorEnabledAsync(user, false); // rotates the security stamp
        await users.ResetAuthenticatorKeyAsync(user);      // the old phone's codes stop working
        await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0);
        await refreshTokens.RevokeAllAsync(user.Id, RefreshTokenStore.Replaced, ct);
        accessCache.Invalidate(user.Id);
    }

    private async Task<bool> VerifyCodeAsync(AppUser user, string code)
    {
        var clean = new string(code.Where(char.IsAsciiDigit).ToArray());
        return clean.Length == 6 &&
               await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, clean);
    }

    private async Task<bool> IsRequiredAsync(AppUser user) =>
        security.Value.RequireAdminTwoFactor && await users.IsInRoleAsync(user, Roles.Admin);

    private Task<AppUser?> FindAsync(Guid id, CancellationToken ct) =>
        db.Users.IgnoreQueryFilters([AppDbContext.TenantFilter]).FirstOrDefaultAsync(u => u.Id == id, ct);

    /// <summary>"abcd efgh ..." in groups of four, easier to type by hand.</summary>
    private static string Group(string key)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < key.Length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(' ');
            sb.Append(char.ToLowerInvariant(key[i]));
        }
        return sb.ToString();
    }
}
