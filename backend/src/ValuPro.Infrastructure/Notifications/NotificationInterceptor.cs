using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ValuPro.Application.Abstractions;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Banks;
using ValuPro.Domain.Calendar;
using ValuPro.Domain.Notifications;
using ValuPro.Domain.Portal;
using ValuPro.Domain.Security;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Notifications;

/// <summary>
/// Raises alerts from what is being saved, so every screen and service that changes a case gets them for free:
/// a case assigned, sent back, ready for review, approved, cancelled or reopened, a visit booked by someone else,
/// and calendar entries put on someone's calendar. The person who did it is never alerted about their own action.
/// Instant emails are queued (EmailState.Pending) and sent by the background worker.
/// </summary>
public sealed class NotificationInterceptor(ICurrentUser me, TimeProvider clock) : SaveChangesInterceptor
{
    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is AppDbContext db) RaiseAsync(db, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is AppDbContext db) await RaiseAsync(db, cancellationToken);
        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private sealed record Draft(Guid UserId, string Kind, string Title, string? Body, string? Link, Guid? AssignmentId);

    private async Task RaiseAsync(AppDbContext db, CancellationToken ct)
    {
        var tracker = db.ChangeTracker;
        var events = tracker.Entries<AssignmentEvent>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        var reassigned = tracker.Entries<Assignment>().Where(e => e.State == EntityState.Modified).ToList();
        var entries = tracker.Entries<CalendarEntry>().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList();
        var requests = tracker.Entries<BankRequest>().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList();
        if (events.Count == 0 && reassigned.Count == 0 && entries.Count == 0 && requests.Count == 0) return;

        var drafts = new List<Draft>();

        async Task<Assignment?> CaseAsync(Guid id) =>
            tracker.Entries<Assignment>().FirstOrDefault(e => e.Entity.Id == id)?.Entity
            ?? await db.Set<Assignment>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);

        static string Link(Assignment a) => $"/assignments/{a.Id}";
        static string About(Assignment a) => $"{a.ApplicantName} · {a.PropertySummary}";

        foreach (var e in events)
        {
            var a = await CaseAsync(e.AssignmentId);
            if (a is null) continue;

            if (e.FromStatus is null)
            {
                drafts.Add(new(a.ValuerId, NotificationKinds.Assigned, $"New case {a.Number} assigned to you", $"{About(a)}. Due {a.DueDate:dd MMM}.", Link(a), a.Id));
                if (a.ReviewerId is { } r)
                    drafts.Add(new(r, NotificationKinds.Reviewer, $"You are the reviewer for {a.Number}", About(a), Link(a), a.Id));
                continue;
            }
            if (e.FromStatus == e.ToStatus) continue;

            switch (AssignmentWorkflow.Classify(e.FromStatus.Value, e.ToStatus))
            {
                case MoveKind.Back:
                    drafts.Add(new(a.ValuerId, NotificationKinds.Returned, $"{a.Number} sent back to {AssignmentWorkflow.Label(e.ToStatus)}",
                        e.Note is { } why ? $"{e.ByName}: {why}" : $"By {e.ByName}.", Link(a), a.Id));
                    break;
                case MoveKind.Cancel:
                    foreach (var u in new[] { a.ValuerId, a.ReviewerId }.OfType<Guid>().Distinct())
                        drafts.Add(new(u, NotificationKinds.Cancelled, $"{a.Number} was cancelled", e.Note is { } r ? $"{e.ByName}: {r}" : $"By {e.ByName}.", Link(a), a.Id));
                    break;
                case MoveKind.Reopen:
                    drafts.Add(new(a.ValuerId, NotificationKinds.Reopened, $"{a.Number} was reopened", $"By {e.ByName}. {About(a)}", Link(a), a.Id));
                    break;
                case MoveKind.Forward when e.ToStatus == AssignmentStatus.SiteVisitScheduled && a.SiteVisitAt is { } at:
                    drafts.Add(new(a.ValuerId, NotificationKinds.VisitBooked, $"Site visit for {a.Number}: {at.ToOffset(India):ddd dd MMM, h:mm tt}",
                        $"Booked by {e.ByName}. {a.PropertySummary}", Link(a), a.Id));
                    break;
                case MoveKind.Forward when e.ToStatus == AssignmentStatus.QualityReview:
                    var reviewers = a.ReviewerId is { } rid ? [rid] : await UsersWithPermissionAsync(db, Permissions.Reports.Approve, ct);
                    foreach (var u in reviewers)
                        drafts.Add(new(u, NotificationKinds.Review, $"{a.Number} is ready for review", $"Draft report by {e.ByName}. {About(a)}", $"/reports/{a.Id}", a.Id));
                    break;
                case MoveKind.Forward when e.ToStatus == AssignmentStatus.Submitted:
                    drafts.Add(new(a.ValuerId, NotificationKinds.Approved, $"{a.Number} approved and submitted", $"{e.Title}. {e.Note}".Trim(), Link(a), a.Id));
                    foreach (var u in await BankUsersAsync(db, a.BankId, a.BranchId, ct))
                        drafts.Add(new(u, NotificationKinds.ReportReady, $"Signed report ready: {a.Number}", About(a), $"/portal/cases/{a.Id}", a.Id));
                    break;
            }
        }

        // Someone else became the valuer or reviewer of an existing case.
        foreach (var entry in reassigned)
        {
            var a = entry.Entity;
            if (Changed(entry, nameof(Assignment.ValuerId)))
                drafts.Add(new(a.ValuerId, NotificationKinds.Assigned, $"{a.Number} is now assigned to you", $"{About(a)}. Due {a.DueDate:dd MMM}.", Link(a), a.Id));
            if (Changed(entry, nameof(Assignment.ReviewerId)) && a.ReviewerId is { } r)
                drafts.Add(new(r, NotificationKinds.Reviewer, $"You are now the reviewer for {a.Number}", About(a), Link(a), a.Id));
        }

        // Calendar entries put on someone else's calendar.
        foreach (var entry in entries)
        {
            var c = entry.Entity;
            if (c.AssigneeId is not { } who) continue;
            if (entry.State == EntityState.Modified && !Changed(entry, nameof(CalendarEntry.AssigneeId))) continue;
            var when = c.Time is { } t ? $"{c.Date:ddd dd MMM}, {t:h:mm tt}" : $"{c.Date:ddd dd MMM}";
            drafts.Add(new(who, NotificationKinds.Entry, $"{c.CreatedByName} added: {c.Title}", $"{when}.{(c.Notes is { } n ? " " + n : "")}",
                $"/calendar?date={c.Date:yyyy-MM-dd}", c.AssignmentId));
        }

        // Requests from the bank portal: new ones go to the office; decisions go back to whoever raised them.
        foreach (var entry in requests)
        {
            var r = entry.Entity;
            if (entry.State == EntityState.Added)
            {
                var code = await db.Set<Bank>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).Where(b => b.Id == r.BankId).Select(b => b.ShortCode).FirstOrDefaultAsync(ct);
                foreach (var u in await UsersWithPermissionAsync(db, Permissions.Assignments.Manage, ct))
                    drafts.Add(new(u, NotificationKinds.Request, $"{code} asked for a valuation: {r.Number}",
                        $"{r.ApplicantName} · {r.PropertyAddress}. Raised by {r.RaisedByName}.", $"/bank-requests?open={r.Id}", null));
            }
            else if (Changed(entry, nameof(BankRequest.Status)) && r.Status == BankRequestStatus.Accepted && r.AssignmentId is { } caseId)
            {
                var number = (await CaseAsync(caseId))?.Number;
                drafts.Add(new(r.RaisedById, NotificationKinds.RequestAccepted, $"{r.Number} accepted{(number is null ? "" : $" as case {number}")}",
                    $"{r.ApplicantName} · {r.PropertyAddress}", $"/portal/cases/{caseId}", caseId));
            }
            else if (Changed(entry, nameof(BankRequest.Status)) && r.Status == BankRequestStatus.Declined)
            {
                drafts.Add(new(r.RaisedById, NotificationKinds.RequestDeclined, $"{r.Number} was declined", r.DeclineReason, "/portal/requests", null));
            }
        }

        drafts = [.. drafts.Where(d => d.UserId != me.UserId).DistinctBy(d => (d.UserId, d.Kind, d.AssignmentId, d.Title))];
        if (drafts.Count == 0) return;

        var ids = drafts.Select(d => d.UserId).Distinct().ToList();
        var noInstant = await db.Set<NotificationSettings>().Where(s => ids.Contains(s.UserId) && !s.EmailInstant).Select(s => s.UserId).ToListAsync(ct);
        var now = clock.GetUtcNow();
        foreach (var d in drafts)
        {
            db.Add(new Notification
            {
                UserId = d.UserId, Kind = d.Kind, Title = d.Title, Body = d.Body, Link = d.Link, AssignmentId = d.AssignmentId, CreatedAt = now,
                EmailState = NotificationKinds.Instant.Contains(d.Kind) && !noInstant.Contains(d.UserId) ? EmailState.Pending : EmailState.None,
            });
        }
    }

    private static bool Changed(EntityEntry entry, string property)
    {
        var p = entry.Property(property);
        return !Equals(p.OriginalValue, p.CurrentValue);
    }

    /// <summary>Active bank staff who can see a case of this bank (the whole bank, or this branch).</summary>
    private static async Task<List<Guid>> BankUsersAsync(AppDbContext db, Guid bankId, Guid? branchId, CancellationToken ct) =>
        await db.Users.Where(u => u.BankId == bankId && (u.BranchId == null || u.BranchId == branchId) && u.Status != UserStatus.Inactive)
            .Select(u => u.Id).ToListAsync(ct);

    /// <summary>Active people whose role grants a permission (e.g. everyone who can approve reports).</summary>
    public static async Task<List<Guid>> UsersWithPermissionAsync(AppDbContext db, string permission, CancellationToken ct) =>
        await (from ur in db.UserRoles
               join rc in db.RoleClaims on ur.RoleId equals rc.RoleId
               join u in db.Users on ur.UserId equals u.Id
               where rc.ClaimType == Permissions.ClaimType && rc.ClaimValue == permission && u.Status != UserStatus.Inactive && u.BankId == null
               select u.Id).Distinct().ToListAsync(ct);
}
