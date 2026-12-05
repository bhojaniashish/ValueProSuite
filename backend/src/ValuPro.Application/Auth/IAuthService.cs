using ValuPro.Application.Common;
using ValuPro.Application.Users;

namespace ValuPro.Application.Auth;

public interface IAuthService
{
    /// <summary>
    /// Password step. Failed when the email/password is wrong or the user is inactive or locked out;
    /// TwoFactorRequired (with a 5-minute challenge) when the account uses an authenticator app.
    /// </summary>
    Task<AuthResult> LoginAsync(LoginRequest request, ClientInfo client, CancellationToken ct = default);

    /// <summary>Authenticator (or recovery) code step. Five wrong codes lock the account like wrong passwords do.</summary>
    Task<AuthResult> LoginTwoFactorAsync(TwoFactorLoginRequest request, ClientInfo client, CancellationToken ct = default);

    /// <summary>Swaps a refresh token for a new one and a new access token. Failed when expired, revoked or no longer valid.</summary>
    Task<AuthResult> RefreshAsync(string refreshToken, ClientInfo client, CancellationToken ct = default);

    /// <summary>Ends the session the refresh token belongs to (all its rotated tokens).</summary>
    Task LogoutAsync(string? refreshToken, CancellationToken ct = default);

    /// <summary>
    /// A fresh session for a signed-in user whose security stamp just changed (2FA turned on or off), replacing
    /// <paramref name="currentRefreshToken"/>'s session. Other sessions stay signed out.
    /// </summary>
    Task<Session?> ReissueAsync(Guid userId, string? currentRefreshToken, ClientInfo client, CancellationToken ct = default);

    Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Changes the signed-in user's own password. Every session ends; a new one is returned for this browser.</summary>
    Task<Result<Session>> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, ClientInfo client, CancellationToken ct = default);

    /// <summary>Emails a password reset link if the address belongs to an active user. Says nothing either way.</summary>
    Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default);

    /// <summary>Sets a new password from an emailed link. Unlocks the account and ends every session.</summary>
    Task<Result<bool>> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default);
}

/// <summary>Two-factor sign-in with an authenticator app, managed by the user themselves.</summary>
public interface ITwoFactorService
{
    Task<TwoFactorStatus> GetStatusAsync(Guid userId, CancellationToken ct = default);

    /// <summary>A new authenticator key to scan. Only while two-factor is off; changes the security stamp.</summary>
    Task<Result<TwoFactorSetup>> BeginSetupAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Turns two-factor on after checking a code from the app; returns the recovery codes (shown once).</summary>
    Task<Result<RecoveryCodes>> EnableAsync(Guid userId, string code, CancellationToken ct = default);

    /// <summary>Turns two-factor off after checking the password. Not for admins, who must keep it.</summary>
    Task<Result<bool>> DisableAsync(Guid userId, string password, CancellationToken ct = default);

    Task<Result<RecoveryCodes>> NewRecoveryCodesAsync(Guid userId, string code, CancellationToken ct = default);

    /// <summary>An admin turns off another user's two-factor (lost phone). They set it up again at next sign-in if required.</summary>
    Task<Result<bool>> ResetForUserAsync(Guid userId, CancellationToken ct = default);
}

public sealed record TwoFactorStatus(bool Enabled, bool Required, int RecoveryCodesLeft);

public sealed record TwoFactorSetup(string SharedKey, string AuthenticatorUri, string QrCodeDataUri);

public sealed record RecoveryCodes(IReadOnlyList<string> Codes);

public sealed record TwoFactorCodeRequest(string Code);

public sealed record TwoFactorDisableRequest(string Password);
