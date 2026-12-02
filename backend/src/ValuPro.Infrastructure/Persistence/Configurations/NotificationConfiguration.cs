using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ValuPro.Domain.Notifications;
using ValuPro.Infrastructure.Identity;

namespace ValuPro.Infrastructure.Persistence.Configurations;

public sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.ToTable("Notifications");
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.TenantId, x.UserId, x.ReadAt, x.CreatedAt });
        b.HasIndex(x => x.EmailState).HasFilter("[EmailState] = 1");
        b.HasIndex(x => new { x.TenantId, x.UserId, x.DedupeKey }).IsUnique().HasFilter("[DedupeKey] IS NOT NULL");
        b.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Body).HasMaxLength(1000);
        b.Property(x => x.Link).HasMaxLength(200);
        b.Property(x => x.DedupeKey).HasMaxLength(120);
    }
}

public sealed class NotificationSettingsConfiguration : IEntityTypeConfiguration<NotificationSettings>
{
    public void Configure(EntityTypeBuilder<NotificationSettings> b)
    {
        b.ToTable("NotificationSettings");
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique();
    }
}

public sealed class NotificationRunConfiguration : IEntityTypeConfiguration<NotificationRun>
{
    public void Configure(EntityTypeBuilder<NotificationRun> b)
    {
        b.ToTable("NotificationRuns");
        b.HasIndex(x => new { x.TenantId, x.Date }).IsUnique();
    }
}
