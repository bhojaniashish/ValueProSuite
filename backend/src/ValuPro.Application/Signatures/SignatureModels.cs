using ValuPro.Application.Common;

namespace ValuPro.Application.Signatures;

/// <summary>How a report was signed. Image now; Aadhaar eSign and DSC tokens are the planned additions.</summary>
public enum SignatureMethod
{
    Image = 0,
    ESign = 1,
    Dsc = 2,
}

public sealed record MySignature(bool HasSignature, DateTimeOffset? UpdatedAt, string FullName, string? RegistrationNo);

/// <summary>What a report needs to print the signer's block.</summary>
public sealed record Signer(Guid UserId, string FullName, string? RegistrationNo, byte[]? SignatureImage, SignatureMethod Method);

public sealed record SignatureImage(Stream Content, string ContentType);

public interface ISignatureService
{
    Task<MySignature> GetMineAsync(CancellationToken ct = default);
    Task<Result<SignatureImage>> OpenMineAsync(CancellationToken ct = default);
    Task<Result<MySignature>> SaveMineAsync(Stream image, string contentType, long size, CancellationToken ct = default);
    Task<Result<MySignature>> RemoveMineAsync(CancellationToken ct = default);
    /// <summary>The signer details for a user (null signature image when they have none).</summary>
    Task<Signer?> SignerAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>My digital signature certificate (DSC), as the account page shows it. Never the key or password.</summary>
public sealed record MyCertificate(
    bool HasCertificate, string? CommonName, string? Issuer, string? SerialNumber, DateTimeOffset? ValidFrom, DateTimeOffset? ValidTo,
    bool Expired, int? DaysLeft, bool NameMatches, DateTimeOffset? UploadedAt);

/// <summary>A certificate that can sign right now (present and in date).</summary>
public sealed record UsableCertificate(string CommonName, string Issuer, string SerialNumber, DateTimeOffset ValidTo);

public sealed record SignedPdf(byte[] Pdf, UsableCertificate Certificate);

/// <summary>Each user's DSC as a .pfx file, kept encrypted, used to digitally sign the final reports they sign.</summary>
public interface ICertificateService
{
    Task<MyCertificate> GetMineAsync(CancellationToken ct = default);
    Task<Result<MyCertificate>> SaveMineAsync(Stream pfx, long size, string? password, CancellationToken ct = default);
    Task<Result<MyCertificate>> RemoveMineAsync(CancellationToken ct = default);

    /// <summary>The user's certificate if it can sign now; null when there is none or it is out of date.</summary>
    Task<UsableCertificate?> UsableAsync(Guid userId, CancellationToken ct = default);
    /// <summary>Signs the PDF with the user's certificate. Null when they have no usable certificate or signing fails.</summary>
    Task<SignedPdf?> SignAsync(Guid userId, byte[] pdf, string reason, string? location, CancellationToken ct = default);
}
