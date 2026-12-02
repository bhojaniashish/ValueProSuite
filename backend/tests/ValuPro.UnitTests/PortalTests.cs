using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Assignments;
using ValuPro.Application.Billing;
using ValuPro.Application.Clients;
using ValuPro.Application.Common;
using ValuPro.Application.Portal;
using ValuPro.Application.Users;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Banks;
using ValuPro.Domain.Billing;
using ValuPro.Domain.Notifications;
using ValuPro.Domain.Portal;
using ValuPro.Domain.Reports;
using ValuPro.Domain.Security;
using ValuPro.Domain.Tenancy;
using ValuPro.Infrastructure.Assignments;
using ValuPro.Infrastructure.Auth;
using ValuPro.Infrastructure.Billing;
using ValuPro.Infrastructure.Clients;
using ValuPro.Infrastructure.Identity;
using ValuPro.Infrastructure.Notifications;
using ValuPro.Infrastructure.Persistence;
using ValuPro.Infrastructure.Portal;
using ValuPro.Infrastructure.Users;

namespace ValuPro.UnitTests;

public class PortalTests : IAsyncLifetime
{
    private sealed class FixedTenant : ITenantContext { public Guid TenantId { get; } = Guid.NewGuid(); }

    /// <summary>2 Dec 2026 from 11:30 IST, one second later on every reading.</summary>
    private sealed class FixedClock : TimeProvider
    {
        private int _ticks;
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 2, 6, 0, 0, TimeSpan.Zero).AddSeconds(Interlocked.Increment(ref _ticks));
    }

    private sealed class Me : ICurrentUser
    {
        public Guid? UserId { get; set; }
        public string? Name { get; set; }
        public HashSet<string> Grants { get; set; } = [];
        public Guid? BankId { get; set; }
        public Guid? BranchId { get; set; }
        public bool IsAuthenticated => true;
        public string? Email => null;
        public bool HasPermission(string permission) => Grants.Contains(permission);
    }

    private sealed class Files : IFileStorage
    {
        public Task<string> UploadAsync(string folder, string fileName, Stream content, string contentType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Uri> GetReadUrlAsync(string blobPath, TimeSpan lifetime, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Stream?> OpenReadAsync(string blobPath, CancellationToken ct = default) => Task.FromResult<Stream?>(new MemoryStream([1, 2, 3]));
        public Task DeleteAsync(string blobPath, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static readonly DateOnly Today = new(2026, 12, 2);

    private readonly FixedTenant _tenant = new();
    private readonly Me _me = new();
    private ServiceProvider _sp = null!;
    private IServiceScope _scope = null!;
    private Guid _office, _valuer, _bankWhole, _bankBranchA;
    private Guid _sbi, _hdfc, _branchA, _branchB, _hdfcBranch;

    private IPortalService Portal => _scope.ServiceProvider.GetRequiredService<IPortalService>();
    private IBankRequestService Inbox => _scope.ServiceProvider.GetRequiredService<IBankRequestService>();
    private AppDbContext Db => _scope.ServiceProvider.GetRequiredService<AppDbContext>();

    public async Task InitializeAsync()
    {
        var name = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddMemoryCache();
        services.AddSingleton<TimeProvider, FixedClock>();
        services.AddSingleton<ITenantContext>(_tenant);
        services.AddSingleton<ICurrentUser>(_me);
        services.AddSingleton<IFileStorage, Files>();
        services.AddSingleton<UserAccessCache>();
        services.AddScoped<NotificationInterceptor>();
        services.AddScoped<AuditingInterceptor>();
        services.AddDbContext<AppDbContext>((sp, o) => o.UseInMemoryDatabase(name)
            .AddInterceptors(sp.GetRequiredService<NotificationInterceptor>(), sp.GetRequiredService<AuditingInterceptor>()));
        services.AddIdentityCore<AppUser>(o => o.Password.RequireNonAlphanumeric = false).AddRoles<AppRole>().AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<INumberSequence, NumberSequenceService>();
        services.AddScoped<IAssignmentService, AssignmentService>();
        services.AddSingleton<IInvoiceRenderer, InvoiceTemplate>();
        services.AddScoped<IBillingService, BillingService>();
        services.AddScoped<IPortalService, PortalService>();
        services.AddScoped<IBankRequestService, BankRequestService>();
        services.AddScoped<IUserAdminService, UserAdminService>();
        _sp = services.BuildServiceProvider();
        _scope = _sp.CreateScope();

        var sbi = new Bank { Name = "State Bank of India", ShortCode = "SBI" };
        var hdfc = new Bank { Name = "HDFC Bank", ShortCode = "HDFC" };
        var a = new BankBranch { Bank = sbi, Name = "Surendranagar Main" };
        var b = new BankBranch { Bank = sbi, Name = "Wadhwan" };
        var h = new BankBranch { Bank = hdfc, Name = "Surendranagar" };
        Db.AddRange(sbi, hdfc, a, b, h, new Tenant { Id = _tenant.TenantId, Name = "Om Engineers", Slug = "om", Phone = "02752 222333" });
        await Db.SaveChangesAsync();
        (_sbi, _hdfc, _branchA, _branchB, _hdfcBranch) = (sbi.Id, hdfc.Id, a.Id, b.Id, h.Id);

        var roles = _scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
        foreach (var r in Roles.All) await roles.CreateAsync(new AppRole(r));
        foreach (var p in Permissions.DefaultsFor(Roles.OfficeStaff))
            await roles.AddClaimAsync((await roles.FindByNameAsync(Roles.OfficeStaff))!, new(Permissions.ClaimType, p));
        // As an old database would have it: the Bank User role still holding office permissions.
        await roles.AddClaimAsync((await roles.FindByNameAsync(Roles.BankUser))!, new(Permissions.ClaimType, Permissions.Assignments.View));

        _office = await UserAsync("Office Desk", Roles.OfficeStaff);
        _valuer = await UserAsync("Priya Sharma", Roles.SeniorValuer);
        _bankWhole = await UserAsync("Regional Office", Roles.BankUser, sbi.Id);
        _bankBranchA = await UserAsync("Anjali Rao", Roles.BankUser, sbi.Id, a.Id);
        AsOffice();
    }

    public async Task DisposeAsync()
    {
        _scope.Dispose();
        await _sp.DisposeAsync();
    }

    private async Task<Guid> UserAsync(string name, string role, Guid? bank = null, Guid? branch = null)
    {
        var users = _scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var u = new AppUser { FullName = name, UserName = name.Replace(" ", "") + "@x.in", Email = name.Replace(" ", "") + "@x.in", TenantId = _tenant.TenantId, BankId = bank, BranchId = branch };
        await users.CreateAsync(u);
        await users.AddToRoleAsync(u, role);
        return u.Id;
    }

    private void AsOffice()
    {
        (_me.UserId, _me.Name, _me.BankId, _me.BranchId) = (_office, "Office Desk", null, null);
        _me.Grants = [.. Permissions.DefaultsFor(Roles.OfficeStaff)];
    }

    private void AsBank(Guid user, Guid? branch)
    {
        (_me.UserId, _me.Name, _me.BankId, _me.BranchId) = (user, user == _bankWhole ? "Regional Office" : "Anjali Rao", _sbi, branch);
        _me.Grants = [Permissions.Portal.Use];
    }

    private async Task<Assignment> CaseAsync(string number, Guid bank, Guid? branch, AssignmentStatus status, DateOnly? due = null)
    {
        var a = new Assignment
        {
            Number = number, BankId = bank, BranchId = branch, Status = status, ApplicantName = "Applicant " + number,
            PropertySummary = "Bungalow, Dudhrej Road", ValuerId = _valuer, DueDate = due ?? Today.AddDays(3), Fee = 5000,
        };
        Db.Add(a);
        await Db.SaveChangesAsync();
        return a;
    }

    private SaveBankRequest Ask(Guid? branch = null) => new(branch, CaseType.Valuation, "Home loan", "HL/77/2026", "Hitesh Parmar", "98250 11111",
        Domain.Properties.PropertyType.Bungalow, "Shivalik Bungalows No. 14, Dudhrej Road", "Surendranagar", "363001", Today.AddDays(7), null, null, null);

    [Fact]
    public async Task Bank_staff_get_the_portal_only_and_unlinked_bank_users_get_nothing()
    {
        var cache = _scope.ServiceProvider.GetRequiredService<UserAccessCache>();

        var linked = (await cache.GetAsync(_bankBranchA, Db))!;
        Assert.Equal([Permissions.Portal.Use], linked.Permissions);
        Assert.Equal(_sbi, linked.BankId);
        Assert.Equal(_branchA, linked.BranchId);

        var unlinked = await UserAsync("Not Linked", Roles.BankUser);
        Assert.Empty((await cache.GetAsync(unlinked, Db))!.Permissions);

        var office = (await cache.GetAsync(_office, Db))!;
        Assert.Contains(Permissions.Assignments.Manage, office.Permissions);
        Assert.DoesNotContain(Permissions.Portal.Use, office.Permissions);
        Assert.Null(office.BankId);
    }

    [Fact]
    public async Task Cases_are_limited_to_the_bank_and_the_branch()
    {
        var a1 = await CaseAsync("VAL/2026/0001", _sbi, _branchA, AssignmentStatus.SiteVisitScheduled, Today.AddDays(-1));
        var b1 = await CaseAsync("VAL/2026/0002", _sbi, _branchB, AssignmentStatus.InvoiceGenerated);
        var h1 = await CaseAsync("VAL/2026/0003", _hdfc, _hdfcBranch, AssignmentStatus.New);

        AsBank(_bankBranchA, _branchA);
        var mine = (await Portal.CasesAsync(new PortalCaseQuery(PortalCaseShow.All))).Value!;
        Assert.Equal(["VAL/2026/0001"], mine.Items.Select(c => c.Number));
        Assert.True(mine.Items[0].Overdue);
        Assert.Equal("Priya Sharma", mine.Items[0].ValuerName);
        Assert.Equal(ErrorKind.NotFound, (await Portal.CaseAsync(b1.Id)).Error!.Kind);
        Assert.Equal(ErrorKind.NotFound, (await Portal.CaseAsync(h1.Id)).Error!.Kind);

        AsBank(_bankWhole, null);
        var all = (await Portal.CasesAsync(new PortalCaseQuery(PortalCaseShow.All))).Value!;
        Assert.Equal(["VAL/2026/0002", "VAL/2026/0001"], all.Items.Select(c => c.Number));
        // The firm's invoicing step looks like "report sent" to the bank.
        Assert.Equal(AssignmentStatus.Submitted, all.Items.Single(c => c.Id == b1.Id).Status);
        Assert.Equal(["VAL/2026/0002"], (await Portal.CasesAsync(new PortalCaseQuery(PortalCaseShow.Done))).Value!.Items.Select(c => c.Number));
        Assert.Equal(["VAL/2026/0001"], (await Portal.CasesAsync(new PortalCaseQuery(PortalCaseShow.Open))).Value!.Items.Select(c => c.Number));
        Assert.True((await Portal.CaseAsync(a1.Id)).IsSuccess);

        _me.BankId = null;
        Assert.Equal(ErrorKind.Forbidden, (await Portal.CasesAsync(new PortalCaseQuery())).Error!.Kind);
    }

    [Fact]
    public async Task Case_detail_shows_milestones_but_not_internal_moves_or_notes()
    {
        var a = await CaseAsync("VAL/2026/0001", _sbi, _branchA, AssignmentStatus.InspectionDone);
        var t0 = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.FromHours(5.5));
        void Ev(int h, AssignmentStatus? from, AssignmentStatus to, string title, string? note = null) =>
            Db.Add(new AssignmentEvent { TenantId = _tenant.TenantId, AssignmentId = a.Id, At = t0.AddHours(h), ByName = "Office Desk", FromStatus = from, ToStatus = to, Title = title, Note = note });
        Ev(0, null, AssignmentStatus.New, "Assignment created", "Assigned to Priya Sharma");
        Ev(1, AssignmentStatus.New, AssignmentStatus.SiteVisitScheduled, "Moved to Site Visit Scheduled");
        Ev(2, AssignmentStatus.SiteVisitScheduled, AssignmentStatus.SiteVisitScheduled, "Details updated", "fee → ₹6,000");
        Ev(3, AssignmentStatus.SiteVisitScheduled, AssignmentStatus.InspectionDone, "Moved to Inspection Done");
        Ev(4, AssignmentStatus.InspectionDone, AssignmentStatus.SiteVisitScheduled, "Sent back", "Photos blurred");
        Ev(5, AssignmentStatus.SiteVisitScheduled, AssignmentStatus.InspectionDone, "Moved to Inspection Done");
        Db.AddRange(
            new ReportFile { AssignmentId = a.Id, Number = 1, Kind = ReportKind.Draft, BlobPath = "r/draft.pdf", GeneratedByName = "x", FairMarketValue = 1 },
            new ReportFile { AssignmentId = a.Id, Number = 2, Kind = ReportKind.Final, BlobPath = "r/final.pdf", GeneratedByName = "x", FairMarketValue = 9_500_000, SignedByName = "Bharat Jobanputra" });
        await Db.SaveChangesAsync();

        AsBank(_bankBranchA, _branchA);
        var d = (await Portal.CaseAsync(a.Id)).Value!;

        Assert.Equal(["Case opened", "Site visit booked", "Site inspection done", "Site inspection done"], d.Events.Select(e => e.Title));
        Assert.Equal(6, d.Steps.Count); // New … Submitted; the invoicing step is not shown
        Assert.NotNull(d.Steps[2].At);
        Assert.Null(d.Steps[3].At);
        var report = Assert.Single(d.Reports);
        Assert.Equal(9_500_000, report.FairMarketValue);

        Assert.True((await Portal.ReportAsync(report.FileId)).IsSuccess);
        var draftId = await Db.Set<ReportFile>().Where(f => f.Kind == ReportKind.Draft).Select(f => f.Id).SingleAsync();
        Assert.Equal(ErrorKind.NotFound, (await Portal.ReportAsync(draftId)).Error!.Kind);

        AsBank(_bankBranchA, _branchB); // same bank, another branch
        Assert.Equal(ErrorKind.NotFound, (await Portal.ReportAsync(report.FileId)).Error!.Kind);
    }

    [Fact]
    public async Task A_request_is_raised_accepted_into_a_case_and_both_sides_are_told()
    {
        AsBank(_bankBranchA, _branchA);
        var raised = (await Portal.RaiseAsync(Ask(branch: _branchB))).Value!; // a branch user can't pick another branch
        Assert.Equal("REQ/2026/0001", raised.Number);
        Assert.Equal(_branchA, raised.BranchId);
        Assert.Equal(BankRequestStatus.Pending, raised.Status);
        Assert.Contains(await Db.Set<Notification>().ToListAsync(), n => n.UserId == _office && n.Kind == NotificationKinds.Request);

        AsOffice();
        var inbox = await Inbox.ListAsync(new BankRequestQuery());
        Assert.Equal(1, inbox.Counts.Pending);
        Assert.Equal("SBI", Assert.Single(inbox.Items).BankShortCode);

        SaveAssignmentRequest Case(Guid bank) => new(bank, _branchA, raised.BankReference, raised.Purpose, raised.ApplicantName, null,
            raised.ApplicantPhone, "Bungalow, Shivalik Bungalows No. 14, Dudhrej Road, Surendranagar", null, _valuer, null, Priority.Medium,
            Today.AddDays(7), null, 5500, null);
        Assert.Equal(ErrorKind.Validation, (await Inbox.AcceptAsync(raised.Id, Case(_hdfc))).Error!.Kind);

        var created = (await Inbox.AcceptAsync(raised.Id, Case(_sbi))).Value!;
        var req = (await Inbox.GetAsync(raised.Id)).Value!;
        Assert.Equal(BankRequestStatus.Accepted, req.Status);
        Assert.Equal(created.Assignment.Id, req.AssignmentId);
        Assert.Equal(created.Assignment.Number, req.AssignmentNumber);
        Assert.Equal("Office Desk", req.DecidedByName);
        Assert.Contains(await Db.Set<Notification>().ToListAsync(), n => n.UserId == _bankBranchA && n.Kind == NotificationKinds.RequestAccepted);
        Assert.Equal(ErrorKind.Conflict, (await Inbox.DeclineAsync(raised.Id, new DeclineRequest("late"))).Error!.Kind);

        AsBank(_bankBranchA, _branchA);
        var mine = (await Portal.CaseAsync(created.Assignment.Id)).Value!;
        Assert.Equal("REQ/2026/0001", mine.RequestNumber);
        Assert.Equal(ErrorKind.Conflict, (await Portal.WithdrawAsync(raised.Id)).Error!.Kind);
    }

    [Fact]
    public async Task Requests_can_be_declined_or_withdrawn_and_stay_within_the_bank()
    {
        AsBank(_bankWhole, null);
        Assert.Equal(ErrorKind.Validation, (await Portal.RaiseAsync(Ask(branch: _hdfcBranch))).Error!.Kind);
        var one = (await Portal.RaiseAsync(Ask(branch: _branchB))).Value!;
        Assert.Equal(_branchB, one.BranchId);
        var two = (await Portal.RaiseAsync(Ask())).Value!;
        Assert.Equal(ErrorKind.Validation, (await Portal.RaiseAsync(Ask() with { NeededBy = Today.AddDays(-1) })).Error!.Kind);

        AsBank(_bankBranchA, _branchA); // can't see branch B's request
        Assert.Empty((await Portal.RequestsAsync()).Value!);
        Assert.Equal(ErrorKind.NotFound, (await Portal.WithdrawAsync(one.Id)).Error!.Kind);

        AsBank(_bankWhole, null);
        Assert.Equal(BankRequestStatus.Withdrawn, (await Portal.WithdrawAsync(two.Id)).Value!.Status);

        AsOffice();
        var declined = (await Inbox.DeclineAsync(one.Id, new DeclineRequest("Outside our area."))).Value!;
        Assert.Equal(BankRequestStatus.Declined, declined.Status);
        Assert.Equal(ErrorKind.Conflict, (await Inbox.DeclineAsync(two.Id, new DeclineRequest("x"))).Error!.Kind);
        var counts = (await Inbox.ListAsync(new BankRequestQuery(Status: null))).Counts;
        Assert.Equal(new BankRequestCounts(0, 0, 1, 1), counts);
        Assert.Contains(await Db.Set<Notification>().ToListAsync(),
            n => n.UserId == _bankWhole && n.Kind == NotificationKinds.RequestDeclined && n.Body == "Outside our area.");
    }

    [Fact]
    public async Task Invoices_show_issued_bank_invoices_for_the_branch_with_dues()
    {
        var a1 = await CaseAsync("VAL/2026/0001", _sbi, _branchA, AssignmentStatus.InvoiceGenerated);
        var b1 = await CaseAsync("VAL/2026/0002", _sbi, _branchB, AssignmentStatus.InvoiceGenerated);
        Invoice Inv(string? number, Guid bank, InvoiceStatus status, Guid caseId, decimal received, DateOnly due) => new()
        {
            Number = number, BankId = bank, BillTo = BillTo.Bank, BillToName = "Bank", Status = status, InvoiceDate = Today.AddDays(-40), DueDate = due,
            Total = 5900, Taxable = 5000, Received = received,
            Lines = [new InvoiceLine { TenantId = _tenant.TenantId, AssignmentId = caseId, Description = "Valuation", Amount = 5000 }],
        };
        Db.AddRange(
            Inv("INV/2026-27/0001", _sbi, InvoiceStatus.Issued, a1.Id, 0, Today.AddDays(-10)),    // overdue
            Inv("INV/2026-27/0002", _sbi, InvoiceStatus.Issued, b1.Id, 5900, Today.AddDays(5)),   // paid, other branch
            Inv(null, _sbi, InvoiceStatus.Draft, a1.Id, 0, Today.AddDays(5)),                     // draft: hidden
            Inv("INV/2026-27/0003", _hdfc, InvoiceStatus.Issued, a1.Id, 0, Today.AddDays(5)));    // other bank: hidden
        await Db.SaveChangesAsync();

        AsBank(_bankBranchA, _branchA);
        var mine = (await Portal.InvoicesAsync()).Value!;
        var inv = Assert.Single(mine.Items);
        Assert.Equal("INV/2026-27/0001", inv.Number);
        Assert.Equal(PaymentState.Overdue, inv.State);
        Assert.Equal(["VAL/2026/0001"], inv.Cases);
        Assert.Equal(5900, mine.Outstanding);
        Assert.Equal(1, mine.OverdueCount);

        AsBank(_bankWhole, null);
        Assert.Equal(2, (await Portal.InvoicesAsync()).Value!.Items.Count);

        var summary = (await Portal.SummaryAsync()).Value!;
        Assert.Equal("Om Engineers", summary.Me.FirmName);
        Assert.Equal(2, summary.Me.Branches.Count);
        Assert.Equal(5900, summary.Outstanding);
    }

    [Fact]
    public async Task Bank_users_must_be_linked_to_a_bank_and_only_they_can_be()
    {
        _me.Grants = [.. Permissions.All];
        var admin = _scope.ServiceProvider.GetRequiredService<IUserAdminService>();
        SaveUserRequest U(string role, Guid? bank, Guid? branch) => new("Kiran Desai", "kiran@x.in", null, null, role, UserStatus.Active, bank, branch);

        Assert.Equal("bankId", (await admin.CreateAsync(U(Roles.BankUser, null, null))).Error!.Field);
        Assert.Equal("bankId", (await admin.CreateAsync(U(Roles.OfficeStaff, _sbi, null))).Error!.Field);
        Assert.Equal("branchId", (await admin.CreateAsync(U(Roles.BankUser, _sbi, _hdfcBranch))).Error!.Field);

        var ok = (await admin.CreateAsync(U(Roles.BankUser, _sbi, _branchA))).Value!.User;
        Assert.Equal("SBI · Surendranagar Main", ok.BankLabel);

        var moved = (await admin.UpdateAsync(ok.Id, U(Roles.BankUser, _hdfc, null))).Value!;
        Assert.Equal(_hdfc, moved.BankId);
        Assert.Null(moved.BranchId);
        Assert.Equal("HDFC", moved.BankLabel);
    }
}
