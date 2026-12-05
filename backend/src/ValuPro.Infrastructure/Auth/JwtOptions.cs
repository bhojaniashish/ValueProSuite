namespace ValuPro.Infrastructure.Auth;

public sealed class JwtOptions
{
    public const string Section = "Jwt";

    public string Issuer { get; set; } = "valupro";
    public string Audience { get; set; } = "valupro-web";

    /// <summary>At least 32 characters. From user-secrets locally and Key Vault in Azure.</summary>
    public string SigningKey { get; set; } = "";

    /// <summary>Access tokens live only in the web app's memory and are renewed from the refresh cookie.</summary>
    public int AccessTokenMinutes { get; set; } = 15;

    /// <summary>A session idle this long ends (each refresh extends it).</summary>
    public int RefreshTokenDays { get; set; } = 14;

    /// <summary>However active, a session ends this long after the password was typed.</summary>
    public int SessionMaxDays { get; set; } = 30;
}

/// <summary>Sign-in rules.</summary>
public sealed class SecurityOptions
{
    public const string Section = "Security";

    /// <summary>
    /// When on, admins must use two-factor sign-in: until they set it up they can do nothing else. Off by default:
    /// two-factor is optional for everyone, admins included.
    /// </summary>
    public bool RequireAdminTwoFactor { get; set; }
}
