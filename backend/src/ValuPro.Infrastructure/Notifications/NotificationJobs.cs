using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ValuPro.Application.Notifications;
using ValuPro.Application.Settings;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Billing;
using ValuPro.Domain.Calendar;
using ValuPro.Domain.Notifications;
using ValuPro.Domain.Security;
using ValuPro.Domain.Signatures;
using ValuPro.Domain.Tenancy;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Notifications;

/// <summary>
/// Background work: send queued instant emails, and each morning raise "visits today", "overdue" and "follow-up today"
/// alerts and email each person a digest of their day. Links in emails use App:WebUrl when it is set.
/// </summary>
public sealed class NotificationJobs(AppDbContext db, IEmailSender email, IConfiguration config, TimeProvider clock, ILogger<NotificationJobs> log)
    : INotificationJobs
{
    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);
    private static readonly CultureInfo InIndia = new("en-IN");
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(India).DateTime);
    private string? WebUrl => config["App:WebUrl"]?.TrimEnd('/') is { Length: > 0 } u ? u : null;

    // ---------------- instant emails ----------------

    public async Task<int> SendPendingEmailsAsync(CancellationToken ct = default)
    {
        var pending = await db.Set<Notification>().Where(n => n.EmailState == EmailState.Pending).OrderBy(n => n.CreatedAt).Take(50).ToListAsync(ct);
        if (pending.Count == 0) return 0;

        var ready = await email.IsReadyAsync(ct);
        var ids = pending.Select(n => n.UserId).Distinct().ToList();
        var addresses = await db.Users.Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.Email }).ToDictionaryAsync(u => u.Id, u => u.Email, ct);
        var firm = await FirmAsync(ct);
        var sent = 0;
        foreach (var n in pending)
        {
            if (!ready || addresses.GetValueOrDefault(n.UserId) is not { Length: > 0 } to)
            {
                n.EmailState = EmailState.Skipped;
                continue;
            }
            try
            {
                await email.SendAsync(to, $"{n.Title} · {firm}", Layout(firm, Esc(n.Title),
                    $"{(n.Body is { } b ? $"<p style=\"margin:0 0 16px;color:#334\">{Esc(b)}</p>" : "")}{Button(n.Link, "Open in ValuPro")}"), ct);
                n.EmailState = EmailState.Sent;
                n.EmailedAt = clock.GetUtcNow();
                sent++;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Notification email {Id} failed", n.Id);
                n.EmailState = EmailState.Failed;
            }
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }

    // ---------------- the morning run ----------------

    public async Task<DailyRunResult> RunDailyAsync(bool force = false, CancellationToken ct = default)
    {
        var today = Today;
        var run = await db.Set<NotificationRun>().FirstOrDefaultAsync(r => r.Date == today, ct);
        if (run is not null && !force) return new DailyRunResult(today, true, run.Created, run.Digests);

        var dayStart = new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), India);
        var open = await db.Set<Assignment>().AsNoTracking()
            .Where(a => a.Status != AssignmentStatus.Submitted && a.Status != AssignmentStatus.InvoiceGenerated && a.Status != AssignmentStatus.Cancelled)
            .ToListAsync(ct);
        var entries = await db.Set<CalendarEntry>().AsNoTracking().Where(e => e.Date == today && !e.Done).ToListAsync(ct);
        var invoices = await db.Set<Invoice>().AsNoTracking()
            .Where(i => i.Status == InvoiceStatus.Issued && i.DueDate < today && i.Received + i.Tds < i.Total).ToListAsync(ct);
        var billers = invoices.Count > 0 ? await NotificationInterceptor.UsersWithPermissionAsync(db, Permissions.Billing.Manage, ct) : [];

        var now = clock.GetUtcNow();
        var drafts = new List<Notification>();
        void Add(Guid user, string kind, string title, string? body, string? link, Guid? caseId, string key) =>
            drafts.Add(new Notification { UserId = user, Kind = kind, Title = title, Body = body, Link = link, AssignmentId = caseId, DedupeKey = key, CreatedAt = now });

        var visitsToday = open.Where(a => a.SiteVisitAt is { } v && v >= dayStart && v < dayStart.AddDays(1)).ToList();
        foreach (var g in visitsToday.GroupBy(a => a.ValuerId))
        {
            var list = g.OrderBy(a => a.SiteVisitAt).ToList();
            Add(g.Key, NotificationKinds.VisitsToday, list.Count == 1 ? "1 site visit today" : $"{list.Count} site visits today",
                string.Join("; ", list.Select(a => $"{a.SiteVisitAt!.Value.ToOffset(India):h:mm tt} {a.Number}, {a.PropertySummary}")),
                $"/calendar?date={today:yyyy-MM-dd}", null, $"visits:{today:yyyy-MM-dd}");
        }
        foreach (var a in open.Where(a => a.DueDate < today))
            Add(a.ValuerId, NotificationKinds.Overdue, $"{a.Number} is overdue", $"Was due {a.DueDate:dd MMM}. {a.ApplicantName} · {a.PropertySummary}",
                $"/assignments/{a.Id}", a.Id, $"overdue:{a.Id}:{a.DueDate:yyyyMMdd}");
        foreach (var e in entries)
            Add(e.AssigneeId ?? e.CreatedById ?? Guid.Empty, NotificationKinds.EntryToday, $"Today: {e.Title}", e.Time is { } t ? $"At {t:h:mm tt}." : null,
                $"/calendar?date={today:yyyy-MM-dd}", e.AssignmentId, $"entry:{e.Id}:{today:yyyyMMdd}");
        foreach (var i in invoices)
            foreach (var u in billers)
                Add(u, NotificationKinds.InvoiceOverdue, $"{i.Number} payment overdue",
                    $"{i.BillToName}: ₹{(i.Total - i.Received - i.Tds).ToString("N0", InIndia)} was due {i.DueDate:dd MMM}.", $"/billing/{i.Id}", null,
                    $"invoice:{i.Id}:{i.DueDate:yyyyMMdd}");

        // DSC renewal reminders 30, 7 and 1 day(s) before expiry, and on the day it lapses.
        var soon = dayStart.AddDays(31);
        var certs = await db.Set<SigningCertificate>().AsNoTracking().Where(c => c.ValidTo < soon && c.ValidTo >= dayStart.AddDays(-1)).ToListAsync(ct);
        foreach (var c in certs)
        {
            var left = DateOnly.FromDateTime(c.ValidTo.ToOffset(India).DateTime).DayNumber - today.DayNumber;
            if (left is not (30 or 7 or 1 or 0)) continue;
            Add(c.UserId, NotificationKinds.CertificateExpiring,
                left == 0 ? "Your digital signature certificate expires today" : $"Your digital signature certificate expires in {left} day{(left == 1 ? "" : "s")}",
                $"{c.CommonName} · valid till {c.ValidTo.ToOffset(India):dd MMM yyyy}. Renew it with your certifying authority and upload the new .pfx; until then reports carry the signature image only.",
                "/account/signature", null, $"dsc:{c.Id}:{left}");
        }

        drafts = [.. drafts.Where(d => d.UserId != Guid.Empty)];
        var keys = drafts.Select(d => d.DedupeKey).ToList();
        var existing = (await db.Set<Notification>().Where(n => keys.Contains(n.DedupeKey)).Select(n => new { n.UserId, n.DedupeKey }).ToListAsync(ct))
            .Select(x => (x.UserId, x.DedupeKey)).ToHashSet();
        var fresh = drafts.Where(d => !existing.Contains((d.UserId, d.DedupeKey))).ToList();
        db.AddRange(fresh);

        var digests = await DigestsAsync(today, dayStart, open, entries, ct);

        if (run is null) db.Add(run = new NotificationRun { Date = today });
        run.RanAt = now;
        run.Created += fresh.Count;
        run.Digests += digests;
        await db.SaveChangesAsync(ct);
        return new DailyRunResult(today, false, fresh.Count, digests);
    }

    /// <summary>One email per person with anything on today: visits, cases due soon or late, reviews waiting, follow-ups.</summary>
    private async Task<int> DigestsAsync(DateOnly today, DateTimeOffset dayStart, List<Assignment> open, List<CalendarEntry> entries, CancellationToken ct)
    {
        if (!await email.IsReadyAsync(ct)) return 0;
        var optedOut = await db.Set<NotificationSettings>().Where(s => !s.EmailDigest).Select(s => s.UserId).ToListAsync(ct);
        var people = await db.Users.Where(u => u.Status != UserStatus.Inactive && u.Email != null && !optedOut.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Email }).ToListAsync(ct);
        var firm = await FirmAsync(ct);
        var sent = 0;

        foreach (var p in people)
        {
            var mine = open.Where(a => a.ValuerId == p.Id).ToList();
            var visits = mine.Where(a => a.SiteVisitAt is { } v && v >= dayStart && v < dayStart.AddDays(1)).OrderBy(a => a.SiteVisitAt).ToList();
            var late = mine.Where(a => a.DueDate < today).OrderBy(a => a.DueDate).ToList();
            var soon = mine.Where(a => a.DueDate >= today && a.DueDate <= today.AddDays(3)).OrderBy(a => a.DueDate).ToList();
            var review = open.Where(a => a.Status == AssignmentStatus.QualityReview && a.ReviewerId == p.Id).ToList();
            var todo = entries.Where(e => (e.AssigneeId ?? e.CreatedById) == p.Id).OrderBy(e => e.Time).ToList();
            if (visits.Count + late.Count + soon.Count + review.Count + todo.Count == 0) continue;

            var html = new StringBuilder();
            Section(html, "Site visits today", visits.Select(a => ($"{a.SiteVisitAt!.Value.ToOffset(India):h:mm tt} · {a.Number}", $"{a.PropertySummary} ({a.ApplicantName})", $"/assignments/{a.Id}")));
            Section(html, "Overdue", late.Select(a => ($"{a.Number} · due {a.DueDate:dd MMM}", $"{a.ApplicantName} · {a.PropertySummary}", $"/assignments/{a.Id}")));
            Section(html, "Due in the next 3 days", soon.Select(a => ($"{a.Number} · due {(a.DueDate == today ? "today" : a.DueDate.ToString("ddd dd MMM", CultureInfo.InvariantCulture))}", $"{a.ApplicantName} · {a.PropertySummary}", $"/assignments/{a.Id}")));
            Section(html, "Waiting for your review", review.Select(a => (a.Number, $"{a.ApplicantName} · {a.PropertySummary}", $"/reports/{a.Id}")));
            Section(html, "Follow-ups today", todo.Select(e => (e.Time is { } t ? $"{t:h:mm tt} · {e.Title}" : e.Title, e.Notes ?? "", $"/calendar?date={today:yyyy-MM-dd}")));
            html.Append(Button("/dashboard", "Open dashboard"));

            var first = p.FullName.Split(' ')[0];
            try
            {
                await email.SendAsync(p.Email!, $"Your day, {today:ddd dd MMM} · {firm}",
                    Layout(firm, $"Good morning, {Esc(first)}", html.ToString(), "You get this because the morning summary is on. Turn it off under Notifications."), ct);
                sent++;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Morning summary to {User} failed", p.Id);
            }
        }
        return sent;
    }

    // ---------------- email layout ----------------

    private async Task<string> FirmAsync(CancellationToken ct) =>
        await db.Set<Tenant>().Select(t => t.Name).FirstOrDefaultAsync(ct) ?? "ValuPro";

    private static string Esc(string s) => WebUtility.HtmlEncode(s);

    private string Href(string link) => WebUrl is { } u ? u + link : link;

    private string Button(string? link, string text) => link is null || WebUrl is null ? "" :
        $"<p style=\"margin:20px 0 0\"><a href=\"{Esc(Href(link))}\" style=\"display:inline-block;padding:10px 18px;border-radius:8px;background:#2b50c4;color:#fff;text-decoration:none;font-weight:600\">{Esc(text)}</a></p>";

    private void Section(StringBuilder html, string title, IEnumerable<(string Head, string Sub, string Link)> rows)
    {
        var list = rows.ToList();
        if (list.Count == 0) return;
        html.Append($"<h3 style=\"margin:20px 0 8px;font-size:14px;color:#16213e\">{Esc(title)} ({list.Count})</h3><ul style=\"margin:0;padding:0;list-style:none\">");
        foreach (var r in list)
        {
            var head = WebUrl is null ? Esc(r.Head) : $"<a href=\"{Esc(Href(r.Link))}\" style=\"color:#2b50c4;text-decoration:none\">{Esc(r.Head)}</a>";
            html.Append($"<li style=\"padding:8px 0;border-top:1px solid #eef1f6\"><b>{head}</b>{(r.Sub.Length > 0 ? $"<br><span style=\"color:#667085;font-size:13px\">{Esc(r.Sub)}</span>" : "")}</li>");
        }
        html.Append("</ul>");
    }

    private static string Layout(string firm, string heading, string body, string? footer = null) =>
        $"<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#16213e;max-width:560px\">" +
        $"<p style=\"margin:0 0 4px;color:#667085;font-size:12px\">{Esc(firm)}</p><h2 style=\"margin:0 0 12px;font-size:18px\">{heading}</h2>{body}" +
        $"<p style=\"margin:28px 0 0;color:#98a2b3;font-size:12px\">{Esc(footer ?? "Sent by ValuPro. You can choose which emails you get under Notifications.")}</p></div>";
}
