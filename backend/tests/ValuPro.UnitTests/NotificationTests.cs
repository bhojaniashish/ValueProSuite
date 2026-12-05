using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Notifications;
using ValuPro.Application.Settings;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Banks;
using ValuPro.Domain.Billing;
using ValuPro.Domain.Calendar;
using ValuPro.Domain.Notifications;
using ValuPro.Domain.Security;
using ValuPro.Domain.Tenancy;
using ValuPro.Infrastructure.Identity;
using ValuPro.Infrastructure.Notifications;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.UnitTests;

public class NotificationTests : IAsyncLifetime
{
    private sealed class FixedTenant : ITenantContext { public Guid TenantId { get; } = Guid.NewGuid(); }

    /// <summary>26 Nov 2026, 7:30 am in India.</summary>
    private sealed class FixedClock : TimeProvider { public override DateTimeOffset GetUtcNow() => new(2026, 11, 26, 2, 0, 0, TimeSpan.Zero); }

    private sealed class Me : ICurrentUser
    {
        public Guid? UserId { get; set; }
        public string? Name => "Rajesh Patel";
        public bool IsAuthenticated => true;
        public string? Email => null;
        public bool HasPermission(string permission) => true;
    }

    private sealed class Outbox : IEmailSender
    {
        public bool Ready { get; set; } = true;
        public List<EmailMessage> Sent { get; } = [];
        public Task<bool> IsReadyAsync(CancellationToken ct = default) => Task.FromResult(Ready);
        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);
    private static readonly DateOnly Today = new(2026, 11, 26);

    private readonly FixedTenant _tenant = new();
    private readonly Me _me = new();
    private readonly Outbox _outbox = new();
    private ServiceProvider _sp = null!;
    private IServiceScope _scope = null!;
    private Guid _admin, _rahul, _neha, _office, _hdfc;

    private AppDbContext Db => _scope.ServiceProvider.GetRequiredService<AppDbContext>();
    private INotificationJobs Jobs => _scope.ServiceProvider.GetRequiredService<INotificationJobs>();
    private INotificationService Svc => _scope.ServiceProvider.GetRequiredService<INotificationService>();

    public async Task InitializeAsync()
    {
        var name = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider, FixedClock>();
        services.AddSingleton<ITenantContext>(_tenant);
        services.AddSingleton<ICurrentUser>(_me);
        services.AddSingleton<IEmailSender>(_outbox);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["App:WebUrl"] = "https://app.example" }).Build());
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        services.AddScoped<AuditingInterceptor>();
        services.AddScoped<NotificationInterceptor>();
        services.AddDbContext<AppDbContext>((sp, o) => o.UseInMemoryDatabase(name)
            .AddInterceptors(sp.GetRequiredService<NotificationInterceptor>(), sp.GetRequiredService<AuditingInterceptor>()));
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<INotificationJobs, NotificationJobs>();
        _sp = services.BuildServiceProvider();
        _scope = _sp.CreateScope();

        AppUser User(string full, string email) => new() { FullName = full, UserName = email, Email = email, TenantId = _tenant.TenantId };
        var admin = User("Rajesh Patel", "rajesh@x.in");
        var rahul = User("Rahul Mehta", "rahul@x.in");
        var neha = User("Neha Joshi", "neha@x.in");
        var office = User("Office Staff", "office@x.in");
        var reviewerRole = new AppRole(Roles.Reviewer);
        var officeRole = new AppRole(Roles.OfficeStaff);
        var hdfc = new Bank { Name = "HDFC Bank", ShortCode = "HDFC" };
        Db.AddRange(admin, rahul, neha, office, reviewerRole, officeRole, hdfc,
            new IdentityRoleClaim<Guid> { RoleId = reviewerRole.Id, ClaimType = Permissions.ClaimType, ClaimValue = Permissions.Reports.Approve },
            new IdentityRoleClaim<Guid> { RoleId = officeRole.Id, ClaimType = Permissions.ClaimType, ClaimValue = Permissions.Billing.Manage },
            new IdentityUserRole<Guid> { UserId = neha.Id, RoleId = reviewerRole.Id },
            new IdentityUserRole<Guid> { UserId = office.Id, RoleId = officeRole.Id },
            new Tenant { Id = _tenant.TenantId, Name = "Om Engineers", Slug = "om" });
        await Db.SaveChangesAsync();
        (_admin, _rahul, _neha, _office, _hdfc) = (admin.Id, rahul.Id, neha.Id, office.Id, hdfc.Id);
        _me.UserId = _admin;
    }

    public async Task DisposeAsync()
    {
        _scope.Dispose();
        await _sp.DisposeAsync();
    }

    private Assignment NewCase(string number, Guid valuer, Guid? reviewer = null, AssignmentStatus status = AssignmentStatus.New, DateOnly? due = null,
        DateTimeOffset? visit = null) => new()
    {
        Number = number, Status = status, BankId = _hdfc, ApplicantName = "Suresh Agarwal", PropertySummary = "Flat, Vesu", ValuerId = valuer,
        ReviewerId = reviewer, DueDate = due ?? Today.AddDays(7), SiteVisitAt = visit,
    };

    private static AssignmentEvent Event(Assignment a, AssignmentStatus? from, AssignmentStatus to, string title, string? note = null) =>
        new() { AssignmentId = a.Id, At = DateTimeOffset.UtcNow, ByName = "Rajesh Patel", FromStatus = from, ToStatus = to, Title = title, Note = note };

    private Task<List<Notification>> AllAsync() => Db.Set<Notification>().AsNoTracking().OrderBy(n => n.Title).ToListAsync();

    [Fact]
    public async Task A_new_case_alerts_its_valuer_and_reviewer_but_not_the_person_who_made_it()
    {
        var a = NewCase("VAL/2026/0042", _rahul, _neha);
        Db.AddRange(a, Event(a, null, AssignmentStatus.New, "Assignment created"));
        var mine = NewCase("VAL/2026/0043", _admin);
        Db.AddRange(mine, Event(mine, null, AssignmentStatus.New, "Assignment created"));
        await Db.SaveChangesAsync();

        var all = await AllAsync();
        Assert.Equal(2, all.Count);
        var assigned = all.Single(n => n.UserId == _rahul);
        Assert.Equal((NotificationKinds.Assigned, "New case VAL/2026/0042 assigned to you", $"/assignments/{a.Id}", EmailState.Pending),
            (assigned.Kind, assigned.Title, assigned.Link, assigned.EmailState));
        Assert.Equal(_tenant.TenantId, assigned.TenantId);
        Assert.Equal(NotificationKinds.Reviewer, all.Single(n => n.UserId == _neha).Kind);
    }

    [Fact]
    public async Task Workflow_moves_alert_the_right_people()
    {
        var a = NewCase("VAL/2026/0050", _rahul, status: AssignmentStatus.DraftPrepared);
        Db.Add(a);
        await Db.SaveChangesAsync();

        // Ready for review with no reviewer set: everyone who can approve reports.
        a.Status = AssignmentStatus.QualityReview;
        Db.Add(Event(a, AssignmentStatus.DraftPrepared, AssignmentStatus.QualityReview, "Moved to Quality Review"));
        await Db.SaveChangesAsync();
        // Sent back with a reason.
        a.Status = AssignmentStatus.DraftPrepared;
        Db.Add(Event(a, AssignmentStatus.QualityReview, AssignmentStatus.DraftPrepared, "Returned to Draft Prepared", "Recheck the land rate"));
        await Db.SaveChangesAsync();
        // Visit booked by the office.
        var b = NewCase("VAL/2026/0051", _rahul, visit: new DateTimeOffset(2026, 11, 28, 11, 0, 0, India));
        Db.AddRange(b, Event(b, AssignmentStatus.New, AssignmentStatus.SiteVisitScheduled, "Site visit scheduled"));
        await Db.SaveChangesAsync();

        var all = await AllAsync();
        var review = all.Single(n => n.Kind == NotificationKinds.Review);
        Assert.Equal((_neha, $"/reports/{a.Id}"), (review.UserId, review.Link));
        var back = all.Single(n => n.Kind == NotificationKinds.Returned);
        Assert.Equal((_rahul, "VAL/2026/0050 sent back to Draft Prepared", "Rajesh Patel: Recheck the land rate"), (back.UserId, back.Title, back.Body));
        var visit = all.Single(n => n.Kind == NotificationKinds.VisitBooked);
        Assert.Equal(("Site visit for VAL/2026/0051: Sat 28 Nov, 11:00 AM", EmailState.None), (visit.Title, visit.EmailState));
    }

    [Fact]
    public async Task Reassigning_and_calendar_entries_alert_the_new_person_and_settings_stop_instant_email()
    {
        Db.Add(new NotificationSettings { UserId = _neha, EmailInstant = false });
        var a = NewCase("VAL/2026/0060", _rahul);
        Db.Add(a);
        await Db.SaveChangesAsync();

        a.ValuerId = _neha;
        Db.Add(new CalendarEntry { Title = "Chase HDFC for NOC", Date = Today.AddDays(1), AssigneeId = _rahul, CreatedById = _admin, CreatedByName = "Rajesh Patel" });
        await Db.SaveChangesAsync();

        var all = await AllAsync();
        var reassigned = all.Single(n => n.UserId == _neha);
        Assert.Equal(("VAL/2026/0060 is now assigned to you", EmailState.None), (reassigned.Title, reassigned.EmailState));
        var entry = all.Single(n => n.Kind == NotificationKinds.Entry);
        Assert.Equal((_rahul, "Rajesh Patel added: Chase HDFC for NOC", "/calendar?date=2026-11-27"), (entry.UserId, entry.Title, entry.Link));
    }

    [Fact]
    public async Task Queued_emails_go_out_once_and_are_skipped_when_email_is_off()
    {
        var a = NewCase("VAL/2026/0070", _rahul);
        Db.AddRange(a, Event(a, null, AssignmentStatus.New, "Assignment created"));
        await Db.SaveChangesAsync();

        Assert.Equal(1, await Jobs.SendPendingEmailsAsync());
        Assert.Equal(0, await Jobs.SendPendingEmailsAsync());
        var mail = Assert.Single(_outbox.Sent);
        Assert.Equal(["rahul@x.in"], mail.To);
        Assert.Equal("New case VAL/2026/0070 assigned to you · Om Engineers", mail.Subject);
        Assert.Contains($"https://app.example/assignments/{a.Id}", mail.HtmlBody);
        Assert.Equal(EmailState.Sent, (await AllAsync()).Single().EmailState);

        _outbox.Ready = false;
        var b = NewCase("VAL/2026/0071", _rahul);
        Db.AddRange(b, Event(b, null, AssignmentStatus.New, "Assignment created"));
        await Db.SaveChangesAsync();
        Assert.Equal(0, await Jobs.SendPendingEmailsAsync());
        Assert.Contains(await AllAsync(), n => n.EmailState == EmailState.Skipped);
    }

    [Fact]
    public async Task Morning_run_raises_reminders_once_and_sends_summaries()
    {
        Db.AddRange(
            NewCase("V1", _rahul, status: AssignmentStatus.SiteVisitScheduled, visit: new DateTimeOffset(2026, 11, 26, 11, 0, 0, India)),
            NewCase("V2", _rahul, status: AssignmentStatus.SiteVisitScheduled, visit: new DateTimeOffset(2026, 11, 26, 15, 30, 0, India)),
            NewCase("L1", _rahul, due: Today.AddDays(-2)),
            NewCase("R1", _admin, _neha, AssignmentStatus.QualityReview),
            new CalendarEntry { Title = "Collect cheque", Date = Today, Time = new TimeOnly(16, 0), CreatedById = _neha, CreatedByName = "Neha Joshi" },
            new Invoice { Number = "INV/26-27/0003", Status = InvoiceStatus.Issued, InvoiceDate = Today.AddDays(-40), DueDate = Today.AddDays(-10),
                BankId = _hdfc, BillToName = "HDFC Bank", Total = 8850 });
        Db.Add(new NotificationSettings { UserId = _admin, EmailDigest = false });
        await Db.SaveChangesAsync();

        var r = await Jobs.RunDailyAsync();
        Assert.False(r.AlreadyRan);
        var all = await AllAsync();
        var visits = all.Single(n => n.Kind == NotificationKinds.VisitsToday);
        Assert.Equal((_rahul, "2 site visits today", "11:00 AM V1, Flat, Vesu; 3:30 PM V2, Flat, Vesu"), (visits.UserId, visits.Title, visits.Body));
        Assert.Equal(_rahul, all.Single(n => n.Kind == NotificationKinds.Overdue).UserId);
        Assert.Equal((_neha, "Today: Collect cheque"), all.Where(n => n.Kind == NotificationKinds.EntryToday).Select(n => (n.UserId, n.Title)).Single());
        Assert.Equal(_office, all.Single(n => n.Kind == NotificationKinds.InvoiceOverdue).UserId);
        Assert.Equal(4, r.Created);

        // Rahul (visits, late case) and Neha (review, follow-up) get a summary; Rajesh turned it off.
        Assert.Equal(2, r.Digests);
        Assert.Equal(["neha@x.in", "rahul@x.in"], _outbox.Sent.SelectMany(m => m.To).Order());
        var rahulMail = _outbox.Sent.Single(m => m.To.Contains("rahul@x.in"));
        Assert.Contains("Site visits today (2)", rahulMail.HtmlBody);
        Assert.Contains("Overdue (1)", rahulMail.HtmlBody);

        Assert.True((await Jobs.RunDailyAsync()).AlreadyRan);
        var again = await Jobs.RunDailyAsync(force: true);
        Assert.Equal(0, again.Created); // no duplicate alerts
    }

    [Fact]
    public async Task Morning_run_reminds_valuers_to_renew_their_DSC()
    {
        ValuPro.Domain.Signatures.SigningCertificate Cert(Guid user, DateTimeOffset validTo) => new()
        {
            UserId = user, BlobPath = "x", PasswordCipher = "x", CommonName = "C", Subject = "CN=C", Issuer = "CA", SerialNumber = "1", Thumbprint = "T",
            ValidFrom = validTo.AddYears(-2), ValidTo = validTo,
        };
        Db.AddRange(Cert(_rahul, new DateTimeOffset(2026, 12, 3, 10, 0, 0, India)),   // 7 days left: remind
                    Cert(_neha, new DateTimeOffset(2026, 12, 8, 10, 0, 0, India)));   // 12 days: not a reminder day
        await Db.SaveChangesAsync();

        await Jobs.RunDailyAsync();
        var alert = (await AllAsync()).Single(n => n.Kind == NotificationKinds.CertificateExpiring);
        Assert.Equal((_rahul, "Your digital signature certificate expires in 7 days", "/account/signature"), (alert.UserId, alert.Title, alert.Link));
    }

    [Fact]
    public async Task People_see_and_clear_only_their_own_alerts()
    {
        var a = NewCase("VAL/2026/0080", _rahul, _neha);
        Db.AddRange(a, Event(a, null, AssignmentStatus.New, "Assignment created"));
        await Db.SaveChangesAsync();

        _me.UserId = _rahul;
        var list = await Svc.ListAsync(false, 30);
        Assert.Equal(1, list.Unread);
        Assert.Equal("New case VAL/2026/0080 assigned to you", Assert.Single(list.Items).Title);
        await Svc.MarkReadAsync(list.Items[0].Id);
        Assert.Equal(0, await Svc.UnreadAsync());

        _me.UserId = _neha;
        Assert.Equal(1, await Svc.UnreadAsync());
        await Svc.MarkAllReadAsync();
        Assert.Equal(0, await Svc.UnreadAsync());

        var prefs = await Svc.SavePrefsAsync(new SaveNotificationPrefs(EmailInstant: false, EmailDigest: true));
        Assert.Equal((false, true, true, "neha@x.in"), (prefs.EmailInstant, prefs.EmailDigest, prefs.EmailReady, prefs.Email));
    }
}
