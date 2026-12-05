using ValuPro.Application.Auth;

namespace ValuPro.Api.Security;

/// <summary>
/// The refresh token lives only in this cookie: HttpOnly (scripts can't read it), Secure, SameSite=Strict and
/// sent only to /api/auth. The web app is served from the same site as the API (Static Web Apps linked backend,
/// or the dev server's proxy), so the cookie is first-party.
/// </summary>
public static class RefreshCookie
{
    public const string Name = "vp_refresh";
    public const string Path = "/api/auth";

    /// <summary>Refresh and sign-out need this header: a plain cross-site form or link can't send it.</summary>
    public const string CsrfHeader = "X-Requested-With";
    public const string CsrfValue = "ValuPro";

    public static void Set(HttpResponse response, IssuedRefreshToken token) =>
        response.Cookies.Append(Name, token.Token, Options(token.ExpiresAt));

    public static void Clear(HttpResponse response) =>
        response.Cookies.Delete(Name, Options(null));

    public static string? Read(HttpRequest request) => request.Cookies[Name];

    public static bool HasCsrfHeader(HttpRequest request) =>
        string.Equals(request.Headers[CsrfHeader].ToString(), CsrfValue, StringComparison.Ordinal);

    public static ClientInfo Client(HttpContext http) =>
        new(http.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null, http.Connection.RemoteIpAddress?.ToString());

    private static CookieOptions Options(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = true, // browsers accept Secure cookies on http://localhost too
        SameSite = SameSiteMode.Strict,
        Path = Path,
        Expires = expires,
        IsEssential = true,
    };
}
