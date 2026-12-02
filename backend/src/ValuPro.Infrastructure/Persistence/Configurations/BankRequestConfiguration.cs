using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Banks;
using ValuPro.Domain.Portal;

namespace ValuPro.Infrastructure.Persistence.Configurations;

public sealed class BankRequestConfiguration : IEntityTypeConfiguration<BankRequest>
{
    public void Configure(EntityTypeBuilder<BankRequest> b)
    {
        b.ToTable("BankRequests");
        b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.Status });
        b.HasIndex(x => new { x.TenantId, x.BankId });
        b.HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BankBranch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Assignment>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Number).HasMaxLength(20).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(12);
        b.Property(x => x.CaseType).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.PropertyType).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.RaisedByName).HasMaxLength(150).IsRequired();
        b.Property(x => x.Purpose).HasMaxLength(100);
        b.Property(x => x.BankReference).HasMaxLength(60);
        b.Property(x => x.ApplicantName).HasMaxLength(150).IsRequired();
        b.Property(x => x.ApplicantPhone).HasMaxLength(20);
        b.Property(x => x.PropertyAddress).HasMaxLength(500).IsRequired();
        b.Property(x => x.City).HasMaxLength(80);
        b.Property(x => x.Pincode).HasMaxLength(10);
        b.Property(x => x.ContactName).HasMaxLength(150);
        b.Property(x => x.ContactPhone).HasMaxLength(20);
        b.Property(x => x.Remarks).HasMaxLength(1000);
        b.Property(x => x.DecidedByName).HasMaxLength(150);
        b.Property(x => x.DeclineReason).HasMaxLength(500);
    }
}
