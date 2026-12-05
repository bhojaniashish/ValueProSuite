using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ValuPro.Api.Security;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Auth;
using ValuPro.Application.Common;
using ValuPro.Application.Users;

namespace ValuPro.Api.Controllers;

/// <summary>
/// Signing in and out. Responses carry a short-lived access token for the Authorization header; the refresh token
/// that renews it is set as an HttpOnly cookie (<see cref="RefreshCookie"/>), never in a body.
/// </summary>
[Route("api/auth")]
public sealed class AuthController(IAuthService auth, ITwoFactorService twoFactor, ICurrentUser currentUser) : ApiControllerBase
{
    /// <summary>Sign in with email and password: a session, or a challenge for the authenticator code.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<TwoFactorChallenge>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        return SignedIn(await auth.LoginAsync(request, RefreshCookie.Client(HttpContext), ct), "Invalid email or password.");
    }

    /// <summary>Second step for accounts with two-factor sign-in: the 6-digit code (or a recovery code).</summary>
    [HttpPost("login/two-factor")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> LoginTwoFactor(TwoFactorLoginRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        return SignedIn(await auth.LoginTwoFactorAsync(request, RefreshCookie.Client(HttpContext), ct),
            "That code didn't work, or the sign-in took too long. Try again.");
    }

    /// <summary>A new access token from the refresh cookie (which is replaced). 401 when the session has ended.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("refresh")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        if (!RefreshCookie.HasCsrfHeader(Request)) return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Missing request header.");
        if (RefreshCookie.Read(Request) is not { Length: > 0 } token)
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Not signed in.");

        var result = await auth.RefreshAsync(token, RefreshCookie.Client(HttpContext), ct);
        if (result.Session is not { } session)
        {
            RefreshCookie.Clear(Response);
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Your session has ended. Sign in again.");
        }
        RefreshCookie.Set(Response, session.Refresh);
        return Ok(session.Response);
    }

    /// <summary>Ends this browser's session.</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (!RefreshCookie.HasCsrfHeader(Request)) return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Missing request header.");
        await auth.LogoutAsync(RefreshCookie.Read(Request), ct);
        RefreshCookie.Clear(Response);
        return NoContent();
    }

    /// <summary>The signed-in user's profile, roles and current permissions.</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType<UserProfile>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        if (currentUser.UserId is not { } id) return Unauthorized();
        var profile = await auth.GetProfileAsync(id, ct);
        return profile is null ? Unauthorized() : Ok(profile);
    }

    /// <summary>Change your own password. Every other session ends; this browser gets a new one.</summary>
    [HttpPost("change-password")]
    [Authorize]
    [EnableRateLimiting("login")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        if (currentUser.UserId is not { } id) return Unauthorized();
        var result = await auth.ChangePasswordAsync(id, request, RefreshCookie.Client(HttpContext), ct);
        if (!result.IsSuccess) return Problem(result.Error!);
        RefreshCookie.Set(Response, result.Value!.Refresh);
        return Ok(result.Value.Response);
    }

    /// <summary>Emails a reset link if the address belongs to an active user. Always answers the same way.</summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("password-reset")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        await auth.ForgotPasswordAsync(request, ct);
        return Accepted();
    }

    /// <summary>Sets a new password from an emailed reset link.</summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("password-reset")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        var result = await auth.ResetPasswordAsync(request, ct);
        return result.IsSuccess ? NoContent() : Problem(result.Error!);
    }

    // ---------------------------------------------------------------- two-factor sign-in (my own)

    [HttpGet("two-factor")]
    [Authorize]
    [ProducesResponseType<TwoFactorStatus>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTwoFactor(CancellationToken ct) =>
        currentUser.UserId is { } id ? Ok(await twoFactor.GetStatusAsync(id, ct)) : Unauthorized();

    /// <summary>A new authenticator key and its QR code. This browser gets a new session (the security stamp changes).</summary>
    [HttpPost("two-factor/setup")]
    [Authorize]
    [ProducesResponseType<TwoFactorSetupResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> StartTwoFactorSetup(CancellationToken ct)
    {
        if (currentUser.UserId is not { } id) return Unauthorized();
        var result = await twoFactor.BeginSetupAsync(id, ct);
        if (!result.IsSuccess) return Problem(result.Error!);
        return await WithNewSessionAsync(id, s => new TwoFactorSetupResponse(result.Value!, s), ct);
    }

    /// <summary>Turns two-factor on with a code from the app. Returns the recovery codes, shown once.</summary>
    [HttpPost("two-factor/enable")]
    [Authorize]
    [EnableRateLimiting("login")]
    [ProducesResponseType<RecoveryCodesResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> TwoFactorEnable(TwoFactorCodeRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        if (currentUser.UserId is not { } id) return Unauthorized();
        var result = await twoFactor.EnableAsync(id, request.Code, ct);
        if (!result.IsSuccess) return Problem(result.Error!);
        return await WithNewSessionAsync(id, s => new RecoveryCodesResponse(result.Value!.Codes, s), ct);
    }

    /// <summary>Turns two-factor off (password needed). Admins can't.</summary>
    [HttpPost("two-factor/disable")]
    [Authorize]
    [EnableRateLimiting("login")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> TwoFactorDisable(TwoFactorDisableRequest request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } id) return Unauthorized();
        if (string.IsNullOrEmpty(request.Password)) return Problem(Error.Validation("Enter your password.", "password"));
        var result = await twoFactor.DisableAsync(id, request.Password, ct);
        if (!result.IsSuccess) return Problem(result.Error!);
        return await WithNewSessionAsync(id, s => s, ct);
    }

    /// <summary>Replaces the recovery codes (the old ones stop working). Needs a current code from the app.</summary>
    [HttpPost("two-factor/recovery-codes")]
    [Authorize]
    [EnableRateLimiting("login")]
    [ProducesResponseType<RecoveryCodes>(StatusCodes.Status200OK)]
    public async Task<IActionResult> NewRecoveryCodes(TwoFactorCodeRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        if (currentUser.UserId is not { } id) return Unauthorized();
        return From(await twoFactor.NewRecoveryCodesAsync(id, request.Code, ct));
    }

    private IActionResult SignedIn(AuthResult result, string failure)
    {
        switch (result.Status)
        {
            case AuthStatus.SignedIn:
                RefreshCookie.Set(Response, result.Session!.Refresh);
                return Ok(result.Session.Response);
            case AuthStatus.TwoFactorRequired:
                return Ok(new TwoFactorChallenge(true, result.Challenge!));
            default:
                return Problem(statusCode: StatusCodes.Status401Unauthorized, title: failure);
        }
    }

    private async Task<IActionResult> WithNewSessionAsync<T>(Guid userId, Func<LoginResponse, T> body, CancellationToken ct)
    {
        var session = await auth.ReissueAsync(userId, RefreshCookie.Read(Request), RefreshCookie.Client(HttpContext), ct);
        if (session is null) return Unauthorized();
        RefreshCookie.Set(Response, session.Refresh);
        return Ok(body(session.Response));
    }
}

public sealed record TwoFactorSetupResponse(TwoFactorSetup Setup, LoginResponse Session);

public sealed record RecoveryCodesResponse(IReadOnlyList<string> Codes, LoginResponse Session);
