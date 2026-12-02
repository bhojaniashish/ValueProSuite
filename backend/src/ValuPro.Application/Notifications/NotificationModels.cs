namespace ValuPro.Application.Notifications;

public sealed record NotificationItem(Guid Id, string Kind, string Title, string? Body, string? Link, DateTimeOffset CreatedAt, bool Read);

public sealed record NotificationList(int Unread, IReadOnlyList<NotificationItem> Items);

public sealed record NotificationPrefs(bool EmailInstant, bool EmailDigest, bool EmailReady, string? Email);

public sealed record SaveNotificationPrefs(bool EmailInstant, bool EmailDigest);

public sealed record DailyRunResult(DateOnly Date, bool AlreadyRan, int Created, int Digests);

public interface INotificationService
{
    Task<NotificationList> ListAsync(bool unreadOnly, int take, CancellationToken ct = default);
    Task<int> UnreadAsync(CancellationToken ct = default);
    Task MarkReadAsync(Guid id, CancellationToken ct = default);
    Task MarkAllReadAsync(CancellationToken ct = default);
    Task<NotificationPrefs> PrefsAsync(CancellationToken ct = default);
    Task<NotificationPrefs> SavePrefsAsync(SaveNotificationPrefs prefs, CancellationToken ct = default);
}

/// <summary>Work the background worker does: send queued emails, and once a day raise reminders and send digests.</summary>
public interface INotificationJobs
{
    Task<int> SendPendingEmailsAsync(CancellationToken ct = default);
    /// <param name="force">Run even if today's run is done (for "send now" from Settings).</param>
    Task<DailyRunResult> RunDailyAsync(bool force = false, CancellationToken ct = default);
}
