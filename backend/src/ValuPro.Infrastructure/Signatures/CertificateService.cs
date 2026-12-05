using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Signatures;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Common;
using ValuPro.Application.Signatures;
using ValuPro.Domain.Signatures;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Signatures;

/// <summary>
/// Digital signature certificates (.pfx) per user. The file and its password are encrypted with ASP.NET Data Protection
/// before they are stored; the private key is only loaded in memory (ephemeral) while a PDF is being signed.
/// </summary>
public sealed class CertificateService(
    AppDbContext db, ICurrentUser me, IFileStorage files, IDataProtectionProvider protection, TimeProvider clock, ILogger<CertificateService> log)
    : ICertificateService
{
    public const long MaxBytes = 100 * 1024;
    private readonly IDataProtector _protector = protection.CreateProtector("ValuPro.SigningCertificates.v1");

    private IQueryable<SigningCertificate> Of(Guid userId) => db.Set<SigningCertificate>().Where(c => c.UserId == userId);

    public async Task<MyCertificate> GetMineAsync(CancellationToken ct = default)
    {
        if (me.UserId is not { } id) return Empty;
        var c = await Of(id).AsNoTracking().FirstOrDefaultAsync(ct);
        if (c is null) return Empty;
        var name = await db.Users.Where(u => u.Id == id).Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? "";
        var now = clock.GetUtcNow();
        return new MyCertificate(true, c.CommonName, c.Issuer, c.SerialNumber, c.ValidFrom, c.ValidTo, c.ValidTo <= now,
            c.ValidTo <= now ? 0 : (int)Math.Ceiling((c.ValidTo - now).TotalDays), SameName(c.CommonName, name), c.UpdatedAt ?? c.CreatedAt);
    }

    private static MyCertificate Empty => new(false, null, null, null, null, null, false, null, false, null);

    /// <summary>Loose match of the certificate's name with the user's ("RAJESH K PATEL" ~ "Rajesh K. Patel").</summary>
    public static bool SameName(string certName, string fullName)
    {
        static string Norm(string s) => new(s.Where(char.IsLetter).Select(char.ToUpperInvariant).ToArray());
        return Norm(certName) == Norm(fullName);
    }

    public async Task<Result<MyCertificate>> SaveMineAsync(Stream pfx, long size, string? password, CancellationToken ct = default)
    {
        if (me.UserId is not { } id) return Error.Forbidden("Sign in again.");
        if (size <= 0 || size > MaxBytes) return Error.Validation("Choose the .pfx / .p12 certificate file (up to 100 KB).", "file");

        using var ms = new MemoryStream();
        await pfx.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        password ??= "";

        X509Certificate2 cert;
        try
        {
            cert = Load(bytes, password);
        }
        catch (CryptographicException)
        {
            return Error.Validation("The password is wrong, or this isn't a certificate (.pfx / .p12) file.", "password");
        }
        catch (InvalidOperationException e)
        {
            return Error.Validation(e.Message, "file");
        }

        using (cert)
        {
            var now = clock.GetUtcNow();
            if (cert.NotAfter.ToUniversalTime() <= now.UtcDateTime) return Error.Validation($"This certificate expired on {cert.NotAfter:dd MMM yyyy}.", "file");
            if (cert.NotBefore.ToUniversalTime() > now.UtcDateTime) return Error.Validation($"This certificate is only valid from {cert.NotBefore:dd MMM yyyy}.", "file");
            if (cert.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is { } usage &&
                (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0)
                return Error.Validation("This certificate isn't meant for signing documents (no digital signature key usage).", "file");

            // Prove it can actually sign a PDF before keeping it.
            try
            {
                Sign(TestPdf(), cert, "Certificate check", null);
            }
            catch (Exception e) when (e is CryptographicException or NotSupportedException or InvalidOperationException)
            {
                log.LogWarning(e, "Uploaded certificate could not sign a test PDF");
                return Error.Validation("This certificate's key can't sign PDFs here. Ask your certifying authority for an RSA document-signing .pfx.", "file");
            }

            var path = await files.UploadAsync($"users/{id:N}", $"dsc-{now:yyyyMMddHHmmss}.pfx.enc",
                new MemoryStream(_protector.Protect(bytes)), "application/octet-stream", ct);

            var row = await Of(id).FirstOrDefaultAsync(ct);
            if (row is null) db.Add(row = new SigningCertificate
            {
                UserId = id, BlobPath = path, PasswordCipher = "", CommonName = "", Subject = "", Issuer = "", SerialNumber = "", Thumbprint = "",
            });
            var oldPath = row.BlobPath == path ? null : row.BlobPath;
            row.BlobPath = path;
            row.PasswordCipher = _protector.Protect(password);
            row.CommonName = Trim(cert.GetNameInfo(X509NameType.SimpleName, false), 200);
            row.Subject = Trim(cert.Subject, 500);
            row.Issuer = Trim(cert.GetNameInfo(X509NameType.SimpleName, true) is { Length: > 0 } iss ? iss : cert.Issuer, 300);
            row.SerialNumber = Trim(cert.SerialNumber, 80);
            row.Thumbprint = cert.Thumbprint;
            row.ValidFrom = cert.NotBefore.ToUniversalTime();
            row.ValidTo = cert.NotAfter.ToUniversalTime();
            await db.SaveChangesAsync(ct);
            if (oldPath is not null) await TryDeleteAsync(oldPath, ct);
        }
        return await GetMineAsync(ct);
    }

    public async Task<Result<MyCertificate>> RemoveMineAsync(CancellationToken ct = default)
    {
        if (me.UserId is not { } id) return Error.Forbidden("Sign in again.");
        var row = await Of(id).FirstOrDefaultAsync(ct);
        if (row is null) return Error.NotFound("No certificate saved.");
        db.Remove(row);
        await db.SaveChangesAsync(ct);
        await TryDeleteAsync(row.BlobPath, ct);
        return await GetMineAsync(ct);
    }

    public async Task<UsableCertificate?> UsableAsync(Guid userId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var c = await Of(userId).AsNoTracking().FirstOrDefaultAsync(ct);
        return c is not null && c.ValidFrom <= now && c.ValidTo > now ? new UsableCertificate(c.CommonName, c.Issuer, c.SerialNumber, c.ValidTo) : null;
    }

    public async Task<SignedPdf?> SignAsync(Guid userId, byte[] pdf, string reason, string? location, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var c = await Of(userId).AsNoTracking().FirstOrDefaultAsync(ct);
        if (c is null || c.ValidFrom > now || c.ValidTo <= now) return null;
        try
        {
            await using var stream = await files.OpenReadAsync(c.BlobPath, ct);
            if (stream is null) return null;
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            using var cert = Load(_protector.Unprotect(ms.ToArray()), _protector.Unprotect(c.PasswordCipher));
            return new SignedPdf(Sign(pdf, cert, reason, location), new UsableCertificate(c.CommonName, c.Issuer, c.SerialNumber, c.ValidTo));
        }
        catch (Exception e) when (e is CryptographicException or InvalidOperationException or NotSupportedException or IOException)
        {
            // Key ring rotated out, file damaged, …: the report still goes out with the signature image.
            log.LogError(e, "Digital signing failed for user {UserId}", userId);
            return null;
        }
    }

    /// <summary>The certificate with its private key from a .pfx (a .pfx can also carry the CA chain).</summary>
    private static X509Certificate2 Load(byte[] pfx, string password)
    {
        var all = X509CertificateLoader.LoadPkcs12Collection(pfx, password, X509KeyStorageFlags.EphemeralKeySet);
        var withKey = all.FirstOrDefault(x => x.HasPrivateKey);
        foreach (var other in all.Where(x => !ReferenceEquals(x, withKey))) other.Dispose();
        return withKey ?? throw new InvalidOperationException("This file has no private key, so it can't sign. Export the certificate with its private key.");
    }

    /// <summary>Adds an invisible PDF signature (adbe.pkcs7.detached, SHA-256) over the whole file.</summary>
    internal static byte[] Sign(byte[] pdf, X509Certificate2 cert, string reason, string? location)
    {
        using var input = new MemoryStream(pdf);
        using var doc = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        DigitalSignatureHandler.ForDocument(doc, new PdfSharpDefaultSigner(cert, PdfMessageDigestType.SHA256, null!),
            new DigitalSignatureOptions { Reason = reason, Location = location ?? "", AppName = "ValuPro" });
        using var output = new MemoryStream();
        doc.Save(output);
        return output.ToArray();
    }

    private static byte[] TestPdf()
    {
        using var doc = new PdfDocument();
        doc.AddPage();
        using var ms = new MemoryStream();
        doc.Save(ms);
        return ms.ToArray();
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];

    private async Task TryDeleteAsync(string path, CancellationToken ct)
    {
        try { await files.DeleteAsync(path, ct); }
        catch (Exception e) { log.LogWarning(e, "Could not delete old certificate file {Path}", path); }
    }
}
