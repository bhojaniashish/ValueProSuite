namespace ValuPro.Application.Auth;

public sealed record LoginRequest(string Email, string Password);

public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, UserProfile User);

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
    PortalBank? Bank = null);

/// <summary>Set for bank staff, who use the bank portal: their bank and, if limited to one, their branch.</summary>
public sealed record PortalBank(Guid BankId, string BankName, string ShortCode, string BrandColor, Guid? BranchId, string? BranchName);
