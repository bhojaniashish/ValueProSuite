using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ValuPro.Domain.Signatures;
using ValuPro.Infrastructure.Identity;

namespace ValuPro.Infrastructure.Persistence.Configurations;

public sealed class SigningCertificateConfiguration : IEntityTypeConfiguration<SigningCertificate>
{
    public void Configure(EntityTypeBuilder<SigningCertificate> b)
    {
        b.ToTable("SigningCertificates");
        b.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique().HasFilter("[IsDeleted] = 0");
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.BlobPath).HasMaxLength(400).IsRequired();
        b.Property(x => x.PasswordCipher).HasMaxLength(2000).IsRequired();
        b.Property(x => x.CommonName).HasMaxLength(200).IsRequired();
        b.Property(x => x.Subject).HasMaxLength(500).IsRequired();
        b.Property(x => x.Issuer).HasMaxLength(300).IsRequired();
        b.Property(x => x.SerialNumber).HasMaxLength(80).IsRequired();
        b.Property(x => x.Thumbprint).HasMaxLength(80).IsRequired();
    }
}
