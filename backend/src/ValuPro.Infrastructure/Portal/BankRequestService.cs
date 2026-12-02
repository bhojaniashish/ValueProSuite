using Microsoft.EntityFrameworkCore;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Assignments;
using ValuPro.Application.Common;
using ValuPro.Application.Portal;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Banks;
using ValuPro.Domain.Portal;
using ValuPro.Domain.Security;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Portal;

/// <summary>The firm's inbox of requests raised by banks in the portal.</summary>
public sealed class BankRequestService(AppDbContext db, ICurrentUser me, IAssignmentService assignments, TimeProvider clock) : IBankRequestService
{
    public async Task<BankRequestList> ListAsync(BankRequestQuery q, CancellationToken ct = default)
    {
        var all = db.Set<BankRequest>().AsNoTracking();
        if (q.BankId is { } bank) all = all.Where(r => r.BankId == bank);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var t = q.Search.Trim();
            all = all.Where(r => r.Number.Contains(t) || r.ApplicantName.Contains(t) || r.PropertyAddress.Contains(t) ||
                                 (r.BankReference != null && r.BankReference.Contains(t)) || r.RaisedByName.Contains(t));
        }
        var counts = await all.GroupBy(r => r.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var shown = q.Status is { } st ? all.Where(r => r.Status == st) : all;
        shown = q.Status == BankRequestStatus.Pending ? shown.OrderBy(r => r.CreatedAt) : shown.OrderByDescending(r => r.CreatedAt);

        return new BankRequestList(
            new BankRequestCounts(counts.GetValueOrDefault(BankRequestStatus.Pending), counts.GetValueOrDefault(BankRequestStatus.Accepted),
                counts.GetValueOrDefault(BankRequestStatus.Declined), counts.GetValueOrDefault(BankRequestStatus.Withdrawn)),
            await ItemsAsync(db, shown.Take(200), ct));
    }

    public async Task<Result<BankRequestItem>> GetAsync(Guid id, CancellationToken ct = default) =>
        (await ItemsAsync(db, db.Set<BankRequest>().AsNoTracking().Where(r => r.Id == id), ct)).FirstOrDefault() is { } item
            ? item
            : Error.NotFound("Request not found.");

    public async Task<Result<AssignmentDetail>> AcceptAsync(Guid id, SaveAssignmentRequest assignment, CancellationToken ct = default)
    {
        if (!me.HasPermission(Permissions.Assignments.Manage)) return Error.Forbidden("You can't accept requests.");
        var req = await db.Set<BankRequest>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (req is null) return Error.NotFound("Request not found.");
        if (req.Status != BankRequestStatus.Pending) return Error.Conflict(Already(req.Status));
        if (assignment.BankId != req.BankId) return Error.Validation("The case must be for the bank that asked for it.", "bankId");

        var created = await assignments.CreateAsync(assignment, ct);
        if (!created.IsSuccess) return created.Error!;

        req.Status = BankRequestStatus.Accepted;
        req.AssignmentId = created.Value!.Assignment.Id;
        req.DecidedAt = clock.GetUtcNow();
        req.DecidedByName = me.Name ?? "Unknown";
        await db.SaveChangesAsync(ct);
        return created;
    }

    public async Task<Result<BankRequestItem>> DeclineAsync(Guid id, DeclineRequest r, CancellationToken ct = default)
    {
        if (!me.HasPermission(Permissions.Assignments.Manage)) return Error.Forbidden("You can't decline requests.");
        var req = await db.Set<BankRequest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (req is null) return Error.NotFound("Request not found.");
        if (req.Status != BankRequestStatus.Pending) return Error.Conflict(Already(req.Status));
        req.Status = BankRequestStatus.Declined;
        req.DeclineReason = r.Reason.Trim();
        req.DecidedAt = clock.GetUtcNow();
        req.DecidedByName = me.Name ?? "Unknown";
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    private static string Already(BankRequestStatus s) => s switch
    {
        BankRequestStatus.Accepted => "This request was already accepted.",
        BankRequestStatus.Declined => "This request was already declined.",
        _ => "The bank withdrew this request.",
    };

    /// <summary>Requests with their bank, branch and case number filled in.</summary>
    internal static async Task<List<BankRequestItem>> ItemsAsync(AppDbContext db, IQueryable<BankRequest> query, CancellationToken ct)
    {
        var rows = await query.ToListAsync(ct);
        if (rows.Count == 0) return [];
        var bankIds = rows.Select(r => r.BankId).Distinct().ToList();
        var branchIds = rows.Where(r => r.BranchId != null).Select(r => r.BranchId!.Value).Distinct().ToList();
        var caseIds = rows.Where(r => r.AssignmentId != null).Select(r => r.AssignmentId!.Value).ToList();
        var banks = await db.Set<Bank>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(b => bankIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
        var branches = await db.Set<BankBranch>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct);
        var cases = await db.Set<Assignment>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(a => caseIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Number, ct);

        return rows.Select(r =>
        {
            var bank = banks.GetValueOrDefault(r.BankId);
            return new BankRequestItem(r.Id, r.Number, r.Status, r.BankId, bank?.ShortCode ?? "—", bank?.BrandColor ?? "#8a94a6",
                r.BranchId, r.BranchId is { } b ? branches.GetValueOrDefault(b) : null, r.RaisedByName, r.CreatedAt, r.CaseType, r.Purpose,
                r.BankReference, r.ApplicantName, r.ApplicantPhone, r.PropertyType, r.PropertyAddress, r.City, r.Pincode, r.NeededBy,
                r.ContactName, r.ContactPhone, r.Remarks, r.DecidedAt, r.DecidedByName, r.DeclineReason, r.AssignmentId,
                r.AssignmentId is { } a ? cases.GetValueOrDefault(a) : null);
        }).ToList();
    }
}
