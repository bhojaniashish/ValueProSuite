using ValuPro.Domain.Common;

namespace ValuPro.Domain.Signatures;

/// <summary>
/// A user's digital signature certificate (DSC) as a PKCS#12 (.pfx) file. The file is stored encrypted and its password
/// is kept encrypted too; final reports the user signs get a PDF digital signature from it. One per user.
/// </summary>
public class SigningCertificate : TenantEntity
{
    public Guid UserId { get; set; }
    /// <summary>The encrypted .pfx in file storage.</summary>
    public required string BlobPath { get; set; }
    public required string PasswordCipher { get; set; }
    public required string CommonName { get; set; }
    public required string Subject { get; set; }
    public required string Issuer { get; set; }
    public required string SerialNumber { get; set; }
    public required string Thumbprint { get; set; }
    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset ValidTo { get; set; }
}
