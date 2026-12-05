using ValuPro.Domain.Common;

namespace ValuPro.Domain.Notifications;

public enum EmailState
{
    /// <summary>In-app only.</summary>
    None = 0,
    Pending = 1,
    Sent = 2,
    Failed = 3,
    /// <summary>Email wasn't set up, or the person has no address.</summary>
    Skipped = 4,
}

public static class NotificationKinds
{
    public const string Assigned = "assigned";
    public const string Reviewer = "reviewer";
    public const string Returned = "returned";
    public const string Review = "review";
    public const string Approved = "approved";
    public const string Cancelled = "cancelled";
    public const string Reopened = "reopened";
    public const string VisitBooked = "visit-booked";
    public const string Entry = "entry";
    public const string VisitsToday = "visits-today";
    public const string Overdue = "overdue";
    public const string InvoiceOverdue = "invoice-overdue";
    public const string EntryToday = "entry-today";
    public const string Request = "request";
    public const string RequestAccepted = "request-accepted";
    public const string RequestDeclined = "request-declined";
    public const string ReportReady = "report-ready";
    public const string CertificateExpiring = "dsc-expiring";

    /// <summary>Worth an email the moment it happens (if the person wants instant emails).</summary>
    public static readonly IReadOnlySet<string> Instant = new HashSet<string> { Assigned, Reviewer, Returned, Review, Approved, Cancelled, Entry, Request, RequestAccepted, RequestDeclined, ReportReady };
}

/// <summary>One alert for one person: shown under the bell, and possibly emailed.</summary>
public class Notification : Entity, ITenantScoped
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public required string Kind { get; set; }
    public required string Title { get; set; }
    public string? Body { get; set; }
    /// <summary>App route to open, e.g. /assignments/{id}.</summary>
    public string? Link { get; set; }
    public Guid? AssignmentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    /// <summary>Stops the daily job from raising the same alert twice (e.g. "overdue:{case}:{due date}").</summary>
    public string? DedupeKey { get; set; }
    public EmailState EmailState { get; set; }
    public DateTimeOffset? EmailedAt { get; set; }
}

/// <summary>Each person's email choices. No row means the defaults (both on).</summary>
public class NotificationSettings : Entity, ITenantScoped
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    /// <summary>Email the moment a case is assigned, sent back, ready for review, approved…</summary>
    public bool EmailInstant { get; set; } = true;
    /// <summary>A morning email with today's visits, what is due and what is late.</summary>
    public bool EmailDigest { get; set; } = true;
}

/// <summary>Marks that the morning job ran for a day, so it runs once.</summary>
public class NotificationRun : Entity, ITenantScoped
{
    public Guid TenantId { get; set; }
    public DateOnly Date { get; set; }
    public DateTimeOffset RanAt { get; set; }
    public int Created { get; set; }
    public int Digests { get; set; }
}
