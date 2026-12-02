using Microsoft.AspNetCore.Identity;
using ValuPro.Domain.Common;
using ValuPro.Domain.Security;

namespace ValuPro.Infrastructure.Identity;

public class AppUser : IdentityUser<Guid>, ITenantScoped
{
    public AppUser() => Id = Guid.CreateVersion7();

    public Guid TenantId { get; set; }
    public required string FullName { get; set; }

    /// <summary>Valuer registration (e.g. RV/2018/MH/0412), architect licence, or blank.</summary>
    public string? RegistrationNo { get; set; }

    public UserStatus Status { get; set; } = UserStatus.Active;

    /// <summary>Set when an admin creates the user or resets the password; cleared once they choose their own.</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>The user's signature image (PNG/JPEG), printed on reports they sign. Later: eSign / DSC.</summary>
    public string? SignatureBlobPath { get; set; }
    public DateTimeOffset? SignatureUpdatedAt { get; set; }

    /// <summary>
    /// Set for bank staff: they sign in to the bank portal only and see this bank's cases. With a <see cref="BranchId"/>,
    /// only that branch's; without, the whole bank (e.g. a regional office).
    /// </summary>
    public Guid? BankId { get; set; }
    public Guid? BranchId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }

    public bool CanSignIn => Status != UserStatus.Inactive;
}
