using Microsoft.EntityFrameworkCore;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Billing;
using ValuPro.Application.Clients;
using ValuPro.Application.Common;
using ValuPro.Application.Portal;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Banks;
using ValuPro.Domain.Billing;
using ValuPro.Domain.Portal;
using ValuPro.Domain.Reports;
using ValuPro.Domain.Tenancy;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Portal;

/// <summary>
/// What bank staff see: their bank's cases (or one branch's), the signed reports, their requests and the firm's invoices.
/// Everything is filtered by the bank and branch on the signed-in user's account, read from the database on each request.
/// </summary>
public sealed class PortalService(
    AppDbContext db, ICurrentUser me, ITenantContext tenant, INumberSequence numbers, IFileStorage files, IBillingService billing,
    TimeProvider clock) : IPortalService
{
    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);
    private const string NotLinked = "Your account isn't linked to a bank yet. Ask the valuation firm to set it up.";

    private sealed record Scope(Guid Bank, Guid? Branch);

    private Scope? Mine => me.BankId is { } b ? new Scope(b, me.BranchId) : null;
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(India).DateTime);

    private IQueryable<Assignment> Cases(Scope s) =>
        db.Set<Assignment>().AsNoTracking().Where(a => a.BankId == s.Bank && (s.Branch == null || a.BranchId == s.Branch));

    private IQueryable<BankRequest> Requests(Scope s) =>
        db.Set<BankRequest>().Where(r => r.BankId == s.Bank && (s.Branch == null || r.BranchId == s.Branch));

    private IQueryable<Invoice> Invoices(Scope s)
    {
        var q = db.Set<Invoice>().AsNoTracking().Where(i => i.BankId == s.Bank && i.BillTo == BillTo.Bank && i.Status == InvoiceStatus.Issued);
        if (s.Branch is { } br)
        {
            var branchCases = db.Set<Assignment>().Where(a => a.BranchId == br).Select(a => (Guid?)a.Id);
            q = q.Where(i => i.Lines.Any(l => branchCases.Contains(l.AssignmentId)));
        }
        return q;
    }

    // ---------------- summary ----------------

    public async Task<Result<PortalSummary>> SummaryAsync(CancellationToken ct = default)
    {
        if (Mine is not { } s) return Error.Forbidden(NotLinked);
        var today = Today;
        var meInfo = await MeAsync(s, ct);

        var open = Cases(s).Where(a => a.Status != AssignmentStatus.Submitted && a.Status != AssignmentStatus.InvoiceGenerated && a.Status != AssignmentStatus.Cancelled);
        var openCount = await open.CountAsync(ct);
        var weekEnd = today.AddDays(7);
        var dueThisWeek = await open.CountAsync(a => a.DueDate >= today && a.DueDate <= weekEnd, ct);
        var overdue = await open.CountAsync(a => a.DueDate < today, ct);

        var since = clock.GetUtcNow().AddDays(-30);
        var scoped = Cases(s).Select(a => a.Id);
        var submitted = await db.Set<AssignmentEvent>().AsNoTracking()
            .Where(e => e.ToStatus == AssignmentStatus.Submitted && e.At >= since && scoped.Contains(e.AssignmentId))
            .Select(e => e.AssignmentId).Distinct().CountAsync(ct);
        var pending = await Requests(s).CountAsync(r => r.Status == BankRequestStatus.Pending, ct);

        var inv = await Invoices(s).ToListAsync(ct);
        var outstanding = inv.Sum(i => i.Outstanding);
        var overdueInvoices = inv.Count(i => i.State(today) == PaymentState.Overdue);

        var withReport = db.Set<ReportFile>().Where(f => f.Kind == ReportKind.Final).Select(f => f.AssignmentId);
        var recent = await ItemsAsync(Cases(s).Where(a => withReport.Contains(a.Id)), ct);
        var upcoming = await ItemsAsync(open.OrderBy(a => a.DueDate).Take(5), ct);

        return new PortalSummary(meInfo, openCount, dueThisWeek, overdue, submitted, pending, outstanding, overdueInvoices,
            recent.OrderByDescending(c => c.SubmittedAt ?? c.CreatedAt).Take(5).ToList(), upcoming);
    }

    private async Task<PortalMe> MeAsync(Scope s, CancellationToken ct)
    {
        var t = await db.Set<Tenant>().AsNoTracking().Where(x => x.Id == tenant.TenantId).Select(x => new { x.Name, x.Phone, x.ContactEmail }).FirstAsync(ct);
        var bank = await db.Set<Bank>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking().FirstAsync(b => b.Id == s.Bank, ct);
        var branches = await db.Set<BankBranch>().AsNoTracking()
            .Where(b => b.BankId == s.Bank && (s.Branch == null || b.Id == s.Branch))
            .OrderBy(b => b.Name).Select(b => new PortalBranch(b.Id, b.Name, b.City)).ToListAsync(ct);
        var branchName = s.Branch is { } br
            ? await db.Set<BankBranch>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).Where(b => b.Id == br).Select(b => b.Name).FirstOrDefaultAsync(ct)
            : null;
        return new PortalMe(t.Name, t.Phone, t.ContactEmail, bank.Id, bank.Name, bank.ShortCode, bank.BrandColor, s.Branch, branchName, branches);
    }

    // ---------------- cases ----------------

    public async Task<Result<PagedResult<PortalCaseItem>>> CasesAsync(PortalCaseQuery q, CancellationToken ct = default)
    {
        if (Mine is not { } s) return Error.Forbidden(NotLinked);
        var cases = Cases(s);
        cases = q.Show switch
        {
            PortalCaseShow.Open => cases.Where(a => a.Status != AssignmentStatus.Submitted && a.Status != AssignmentStatus.InvoiceGenerated && a.Status != AssignmentStatus.Cancelled),
            PortalCaseShow.Done => cases.Where(a => a.Status == AssignmentStatus.Submitted || a.Status == AssignmentStatus.InvoiceGenerated),
            _ => cases,
        };
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var t = q.Search.Trim();
            cases = cases.Where(a => a.Number.Contains(t) || a.ApplicantName.Contains(t) || a.PropertySummary.Contains(t) || (a.BankReference != null && a.BankReference.Contains(t)));
        }
        cases = q.Show == PortalCaseShow.Open ? cases.OrderBy(a => a.DueDate).ThenBy(a => a.Number) : cases.OrderByDescending(a => a.CreatedAt);

        var size = Math.Clamp(q.PageSize, 1, 100);
        var page = Math.Max(1, q.Page);
        var total = await cases.CountAsync(ct);
        var items = await ItemsAsync(cases.Skip((page - 1) * size).Take(size), ct);
        return new PagedResult<PortalCaseItem>(items, total, page, size);
    }

    public async Task<Result<PortalCaseDetail>> CaseAsync(Guid id, CancellationToken ct = default)
    {
        if (Mine is not { } s) return Error.Forbidden(NotLinked);
        var a = await Cases(s).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Error.NotFound("Case not found.");
        var item = (await ItemsAsync(Cases(s).Where(x => x.Id == id), ct)).Single();

        var events = await db.Set<AssignmentEvent>().AsNoTracking().Where(e => e.AssignmentId == id).OrderBy(e => e.At)
            .Select(e => new { e.At, e.FromStatus, e.ToStatus }).ToListAsync(ct);

        // Each stage the bank cares about, with when it was first reached.
        var stages = AssignmentWorkflow.Stages.Where(x => x != AssignmentStatus.InvoiceGenerated).ToList();
        var steps = stages.Select(st => new PortalStep(st, st == AssignmentStatus.New
            ? a.CreatedAt
            : events.Where(e => e.ToStatus == st || (st == AssignmentStatus.Submitted && e.ToStatus == AssignmentStatus.InvoiceGenerated))
                .Select(e => (DateTimeOffset?)e.At).FirstOrDefault())).ToList();
        // A stage reached later than one further along (sent back and redone) still counts as reached.
        var reachedIndex = AssignmentWorkflow.Index(Visible(a.Status));
        steps = steps.Select((st, k) => st.At is null && a.Status != AssignmentStatus.Cancelled && k <= reachedIndex ? st with { At = a.CreatedAt } : st).ToList();

        var milestones = new List<PortalEvent>();
        foreach (var e in events)
        {
            var title = e.FromStatus switch
            {
                null => "Case opened",
                AssignmentStatus.Cancelled => "Case reopened",
                _ when e.ToStatus == AssignmentStatus.Cancelled => "Case cancelled",
                { } from when e.ToStatus == from => null,  // detail edits are internal
                { } from when AssignmentWorkflow.Classify(from, e.ToStatus) != MoveKind.Forward => null, // sent back: internal
                _ => e.ToStatus switch
                {
                    AssignmentStatus.SiteVisitScheduled => "Site visit booked",
                    AssignmentStatus.InspectionDone => "Site inspection done",
                    AssignmentStatus.DraftPrepared => "Report being prepared",
                    AssignmentStatus.QualityReview => "Report under review",
                    AssignmentStatus.Submitted => "Signed report sent to the bank",
                    _ => null,
                },
            };
            if (title is not null) milestones.Add(new PortalEvent(e.At, title));
        }

        var reports = await db.Set<ReportFile>().AsNoTracking().Where(f => f.AssignmentId == id && f.Kind == ReportKind.Final)
            .OrderByDescending(f => f.Number)
            .Select(f => new PortalReport(f.Id, f.Number, f.CreatedAt, f.SignedByName, f.FairMarketValue, f.SignatureMethod == "Dsc" ? f.CertificateName : null)).ToListAsync(ct);
        var request = await db.Set<BankRequest>().AsNoTracking().Where(r => r.AssignmentId == id).Select(r => r.Number).FirstOrDefaultAsync(ct);

        return new PortalCaseDetail(item, a.Purpose, request, steps, milestones, reports);
    }

    public async Task<Result<PortalFile>> ReportAsync(Guid fileId, CancellationToken ct = default)
    {
        if (Mine is not { } s) return Error.Forbidden(NotLinked);
        var scoped = Cases(s).Select(a => a.Id);
        var f = await db.Set<ReportFile>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == fileId && x.Kind == ReportKind.Final && scoped.Contains(x.AssignmentId), ct);
        if (f is null) return Error.NotFound("Report not found.");
        var stream = await files.OpenReadAsync(f.BlobPath, ct);
        return stream is null ? Error.NotFound("The report file is missing.") : new PortalFile(stream, Path.GetFileName(f.BlobPath));
    }

    /// <summary>The bank doesn't see the firm's own invoicing step; to them the report has simply been sent.</summary>
    private static AssignmentStatus Visible(AssignmentStatus s) => s == AssignmentStatus.InvoiceGenerated ? AssignmentStatus.Submitted : s;

    private async Task<List<PortalCaseItem>> ItemsAsync(IQueryable<Assignment> query, CancellationToken ct)
    {
        var rows = await query.Select(a => new
        {
            a.Id, a.Number, a.CaseType, a.BankReference, a.ApplicantName, a.PropertySummary, a.BranchId, a.Status, a.DueDate, a.ValuerId,
            a.SiteVisitAt, a.CreatedAt,
        }).ToListAsync(ct);
        if (rows.Count == 0) return [];

        var ids = rows.Select(r => r.Id).ToList();
        var valuerIds = rows.Select(r => r.ValuerId).Distinct().ToList();
        var branchIds = rows.Where(r => r.BranchId != null).Select(r => r.BranchId!.Value).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => valuerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var branches = await db.Set<BankBranch>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct);
        var submitted = (await db.Set<AssignmentEvent>().AsNoTracking()
                .Where(e => ids.Contains(e.AssignmentId) && e.ToStatus == AssignmentStatus.Submitted)
                .Select(e => new { e.AssignmentId, e.At }).ToListAsync(ct))
            .GroupBy(e => e.AssignmentId).ToDictionary(g => g.Key, g => g.Max(e => e.At));
        var withReport = (await db.Set<ReportFile>().AsNoTracking().Where(f => ids.Contains(f.AssignmentId) && f.Kind == ReportKind.Final)
            .Select(f => f.AssignmentId).Distinct().ToListAsync(ct)).ToHashSet();
        var today = Today;

        return rows.Select(r => new PortalCaseItem(
            r.Id, r.Number, r.CaseType, r.BankReference, r.ApplicantName, r.PropertySummary,
            r.BranchId is { } b ? branches.GetValueOrDefault(b) : null,
            Visible(r.Status), r.DueDate, AssignmentWorkflow.IsOpen(r.Status) && r.DueDate < today,
            people.GetValueOrDefault(r.ValuerId) ?? "—", r.SiteVisitAt,
            submitted.TryGetValue(r.Id, out var at) ? at : null, withReport.Contains(r.Id), r.CreatedAt)).ToList();
    }

    // ---------------- requests ----------------

    public async Task<Result<IReadOnlyList<BankRequestItem>>> RequestsAsync(CancellationToken ct = default)
    {
        if (Mine is not { } s) return Error.Forbidden(NotLinked);
        return Result<IReadOnlyList<BankRequestItem>>.Ok(await BankRequestService.ItemsAsync(db, Requests(s).AsNoTracking().OrderByDescending(r => r.CreatedAt), ct));
    }

    public async Task<Result<BankRequestItem>> RaiseAsync(SaveBankRequest r, CancellationToken ct = default)
    {
        if (Mine is not { } s) return Error.Forbidden(NotLinked);
        var branch = s.Branch ?? r.BranchId;
        if (s.Branch is null && r.BranchId is { } chosen && !await db.Set<BankBranch>().AnyAsync(b => b.Id == chosen && b.BankId == s.Bank, ct))
            return Error.Validation("Choose one of your bank's branches.", "branchId");
        if (r.NeededBy is { } by && by < Today) return Error.Validation("The date can't be in the past.", "neededBy");

        var year = clock.GetUtcNow().ToOffset(India).Year;
        var number = $"REQ/{year}/{await numbers.NextAsync($"request:{year}", ct):0000}";
        var req = new BankRequest
        {
            Number = number, BankId = s.Bank, BranchId = branch, RaisedById = me.UserId ?? Guid.Empty, RaisedByName = me.Name ?? "Bank user",
            CaseType = r.CaseType, Purpose = Clean(r.Purpose), BankReference = Clean(r.BankReference),
            ApplicantName = r.ApplicantName.Trim(), ApplicantPhone = Clean(r.ApplicantPhone),
            PropertyType = r.PropertyType, PropertyAddress = r.PropertyAddress.Trim(), City = Clean(r.City), Pincode = Clean(r.Pincode),
            NeededBy = r.NeededBy, ContactName = Clean(r.ContactName), ContactPhone = Clean(r.ContactPhone), Remarks = Clean(r.Remarks),
        };
        db.Add(req);
        await db.SaveChangesAsync(ct);
        return (await BankRequestService.ItemsAsync(db, db.Set<BankRequest>().AsNoTracking().Where(x => x.Id == req.Id), ct)).Single();
    }

    public async Task<Result<BankRequestItem>> WithdrawAsync(Guid id, CancellationToken ct = default)
    {
        if (Mine is not { } s) return Error.Forbidden(NotLinked);
        var req = await Requests(s).FirstOrDefaultAsync(r => r.Id == id, ct);
        if (req is null) return Error.NotFound("Request not found.");
        if (req.Status != BankRequestStatus.Pending) return Error.Conflict("Only a request still waiting can be withdrawn.");
        req.Status = BankRequestStatus.Withdrawn;
        req.DecidedAt = clock.GetUtcNow();
        req.DecidedByName = me.Name ?? "Bank user";
        await db.SaveChangesAsync(ct);
        return (await BankRequestService.ItemsAsync(db, db.Set<BankRequest>().AsNoTracking().Where(x => x.Id == id), ct)).Single();
    }

    // ---------------- invoices ----------------

    public async Task<Result<PortalInvoices>> InvoicesAsync(CancellationToken ct = default)
    {
        if (Mine is not { } s) return Error.Forbidden(NotLinked);
        var today = Today;
        var list = await Invoices(s).Include(i => i.Lines).OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.Number).ToListAsync(ct);
        var caseIds = list.SelectMany(i => i.Lines).Where(l => l.AssignmentId != null).Select(l => l.AssignmentId!.Value).Distinct().ToList();
        var numbersById = await db.Set<Assignment>().AsNoTracking().Where(a => caseIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Number, ct);
        var items = list.Select(i => new PortalInvoice(i.Id, i.Number ?? "", i.InvoiceDate, i.DueDate, i.Total, i.Received, i.Tds, i.Outstanding,
            i.State(today), i.Lines.Where(l => l.AssignmentId != null).Select(l => numbersById.GetValueOrDefault(l.AssignmentId!.Value) ?? "").Where(n => n != "").Distinct().ToList())).ToList();
        return new PortalInvoices(items.Sum(i => i.Outstanding), items.Count(i => i.State == PaymentState.Overdue), items);
    }

    public async Task<Result<PortalFile>> InvoicePdfAsync(Guid id, CancellationToken ct = default)
    {
        if (Mine is not { } s) return Error.Forbidden(NotLinked);
        if (!await Invoices(s).AnyAsync(i => i.Id == id, ct)) return Error.NotFound("Invoice not found.");
        var pdf = await billing.PdfAsync(id, ct);
        return pdf.IsSuccess ? new PortalFile(new MemoryStream(pdf.Value!.Content), pdf.Value.FileName) : pdf.Error!;
    }

    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}
