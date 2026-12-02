using Microsoft.EntityFrameworkCore;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Notifications;
using ValuPro.Application.Settings;
using ValuPro.Domain.Notifications;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Notifications;

/// <summary>The signed-in person's alerts and email choices.</summary>
public sealed class NotificationService(AppDbContext db, ICurrentUser me, IEmailSender email, TimeProvider clock) : INotificationService
{
    private Guid UserId => me.UserId ?? Guid.Empty;

    private IQueryable<Notification> Mine => db.Set<Notification>().Where(n => n.UserId == UserId);

    public async Task<NotificationList> ListAsync(bool unreadOnly, int take, CancellationToken ct = default)
    {
        var q = Mine;
        if (unreadOnly) q = q.Where(n => n.ReadAt == null);
        var items = await q.OrderByDescending(n => n.CreatedAt).Take(Math.Clamp(take, 1, 100))
            .Select(n => new NotificationItem(n.Id, n.Kind, n.Title, n.Body, n.Link, n.CreatedAt, n.ReadAt != null)).ToListAsync(ct);
        return new NotificationList(await UnreadAsync(ct), items);
    }

    public Task<int> UnreadAsync(CancellationToken ct = default) => Mine.CountAsync(n => n.ReadAt == null, ct);

    public async Task MarkReadAsync(Guid id, CancellationToken ct = default)
    {
        var n = await Mine.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (n is null || n.ReadAt is not null) return;
        n.ReadAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    public async Task MarkAllReadAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        foreach (var n in await Mine.Where(x => x.ReadAt == null).ToListAsync(ct)) n.ReadAt = now;
        await db.SaveChangesAsync(ct);
    }

    public async Task<NotificationPrefs> PrefsAsync(CancellationToken ct = default)
    {
        var s = await db.Set<NotificationSettings>().AsNoTracking().FirstOrDefaultAsync(x => x.UserId == UserId, ct) ?? new NotificationSettings();
        var address = await db.Users.Where(u => u.Id == UserId).Select(u => u.Email).FirstOrDefaultAsync(ct);
        return new NotificationPrefs(s.EmailInstant, s.EmailDigest, await email.IsReadyAsync(ct), address);
    }

    public async Task<NotificationPrefs> SavePrefsAsync(SaveNotificationPrefs p, CancellationToken ct = default)
    {
        var s = await db.Set<NotificationSettings>().FirstOrDefaultAsync(x => x.UserId == UserId, ct);
        if (s is null) db.Add(s = new NotificationSettings { UserId = UserId });
        s.EmailInstant = p.EmailInstant;
        s.EmailDigest = p.EmailDigest;
        await db.SaveChangesAsync(ct);
        return await PrefsAsync(ct);
    }
}
