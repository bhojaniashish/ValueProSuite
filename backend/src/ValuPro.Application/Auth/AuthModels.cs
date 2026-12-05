namespace ValuPro.Application.Auth;

public sealed record LoginRequest(string Email, string Password);

/// <summary>Second step of signing in: the challenge from the first step and a code from the authenticator app (or a recovery code).</summary>
public sealed record TwoFactorLoginRequest(string Challenge, string Code);

public sealed record ForgotPasswordRequest(string Email);

public sealed record ResetPasswordRequest(string Email, string Token, string NewPassword);

/// <summary>What the web app holds in memory: a short-lived access token and the profile. The refresh token travels only in an HttpOnly cookie.</summary>
public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, UserProfile User);

/// <summary>Returned by the password step when the account uses two-factor sign-in.</summary>
public sealed record TwoFactorChallenge(bool TwoFactorRequired, string Challenge);

public sealed record UserProfile(
    Guid Id,
    string Email,
    string FullName,
    string? RegistrationNo,
    Guid TenantId,
    string TenantName,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    bool MustChangePassword,
    PortalBank? Bank = null,
    bool TwoFactorEnabled = false,
    // An admin without two-factor sign-in: they get no permissions until they set it up.
    bool MustSetUpTwoFactor = false);

/// <summary>Set for bank staff, who use the bank portal: their bank and, if limited to one, their branch.</summary>
public sealed record PortalBank(Guid BankId, string BankName, string ShortCode, string BrandColor, Guid? BranchId, string? BranchName);

/// <summary>Where a sign-in comes from, kept with the session.</summary>
public sealed record ClientInfo(string? UserAgent, string? IpAddress);

/// <summary>A new refresh token for the cookie (never in a response body).</summary>
public sealed record IssuedRefreshToken(string Token, DateTimeOffset ExpiresAt);

/// <summary>A signed-in session: the response body and the refresh token for the cookie.</summary>
public sealed record Session(LoginResponse Response, IssuedRefreshToken Refresh);

public enum AuthStatus { Failed, TwoFactorRequired, SignedIn }

public sealed record AuthResult(AuthStatus Status, Session? Session = null, string? Challenge = null)
{
    public static readonly AuthResult Failed = new(AuthStatus.Failed);
}
