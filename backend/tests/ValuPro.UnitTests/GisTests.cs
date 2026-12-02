using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Common;
using ValuPro.Application.Gis;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Banks;
using ValuPro.Domain.Inspections;
using ValuPro.Domain.Properties;
using ValuPro.Domain.Valuations;
using ValuPro.Infrastructure.Gis;
using ValuPro.Infrastructure.Identity;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.UnitTests;

public class GisTests : IAsyncLifetime
{
    private sealed class FixedTenant : ITenantContext { public Guid TenantId { get; } = Guid.NewGuid(); }

    /// <summary>2 Dec 2026, 11:30 in India.</summary>
    private sealed class FixedClock : TimeProvider { public override DateTimeOffset GetUtcNow() => new(2026, 12, 2, 6, 0, 0, TimeSpan.Zero); }

    private sealed class Me : ICurrentUser
    {
        public static readonly Guid Id = Guid.NewGuid();
        public static HashSet<string> Denied = [];
        public Guid? UserId => Id;
        public string? Name => "Bharat Jobanputra";
        public bool IsAuthenticated => true;
        public string? Email => null;
        public bool HasPermission(string permission) => !Denied.Contains(permission);
    }

    private static readonly DateOnly Today = new(2026, 12, 2);

    // Dudhrej Road, Surendranagar, and points around it.
    private const decimal Lat = 22.7362m, Lng = 71.6528m;

    private readonly FixedTenant _tenant = new();
    private ServiceProvider _sp = null!;
    private IServiceScope _scope = null!;
    private Guid _hdfc, _sbi, _other;

    private IGisService Svc => _scope.ServiceProvider.GetRequiredService<IGisService>();
    private AppDbContext Db => _scope.ServiceProvider.GetRequiredService<AppDbContext>();

    public async Task InitializeAsync()
    {
        Me.Denied = [];
        var name = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider, FixedClock>();
        services.AddSingleton<ITenantContext>(_tenant);
        services.AddSingleton<ICurrentUser, Me>();
        services.AddScoped<AuditingInterceptor>();
        services.AddDbContext<AppDbContext>((sp, o) => o.UseInMemoryDatabase(name).AddInterceptors(sp.GetRequiredService<AuditingInterceptor>()));
        services.AddScoped<IGisService, GisService>();
        _sp = services.BuildServiceProvider();
        _scope = _sp.CreateScope();

        var hdfc = new Bank { Name = "HDFC Bank", ShortCode = "HDFC", BrandColor = "#004C8F" };
        var sbi = new Bank { Name = "State Bank of India", ShortCode = "SBI" };
        var other = new AppUser { FullName = "Priya Sharma", UserName = "priya", TenantId = _tenant.TenantId };
        Db.AddRange(hdfc, sbi, other, new AppUser { Id = Me.Id, FullName = "Bharat Jobanputra", UserName = "bharat", TenantId = _tenant.TenantId });
        await Db.SaveChangesAsync();
        (_hdfc, _sbi, _other) = (hdfc.Id, sbi.Id, other.Id);
    }

    public async Task DisposeAsync()
    {
        _scope.Dispose();
        await _sp.DisposeAsync();
    }

    private async Task<Property> PropertyAsync(string code, decimal? lat, decimal? lng, PropertyType type = PropertyType.Bungalow,
        decimal? built = 2000, decimal? land = 2400)
    {
        var p = new Property
        {
            Code = code, Type = type, OwnerName = "Owner " + code, Address = code + " Dudhrej Road", City = "Surendranagar",
            Latitude = lat, Longitude = lng, BuiltUpArea = built, LandArea = land,
        };
        Db.Add(p);
        await Db.SaveChangesAsync();
        return p;
    }

    private async Task<Assignment> CaseAsync(Property p, string number, AssignmentStatus status, Guid? bank = null, Guid? valuer = null,
        DateOnly? due = null, decimal? value = null, DateTimeOffset? created = null)
    {
        var a = new Assignment
        {
            Number = number, Status = status, BankId = bank ?? _hdfc, ApplicantName = "Applicant " + number, PropertySummary = "Bungalow",
            PropertyId = p.Id, ValuerId = valuer ?? Me.Id, DueDate = due ?? Today.AddDays(5),
        };
        Db.Add(a);
        await Db.SaveChangesAsync();
        if (created is { } at)
        {
            a.CreatedAt = at;
            await Db.SaveChangesAsync();
        }
        if (value is { } v)
        {
            Db.Add(new Valuation { AssignmentId = a.Id, FairMarketValue = v, ValuedAt = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero), ValuedByName = "Bharat Jobanputra" });
            await Db.SaveChangesAsync();
        }
        return a;
    }

    [Fact]
    public async Task Map_colours_properties_by_latest_case_and_lists_the_unmapped_ones()
    {
        var open = await PropertyAsync("PR0001", Lat, Lng);
        var done = await PropertyAsync("PR0002", 22.7369m, 71.6534m);
        var none = await PropertyAsync("PR0003", 22.7069m, 71.6702m);
        var cancelledOnly = await PropertyAsync("PR0004", 22.7012m, 71.6215m);
        await PropertyAsync("PR0005", null, null);

        await CaseAsync(open, "VAL/2026/0001", AssignmentStatus.InspectionDone, due: Today.AddDays(-1));
        await CaseAsync(done, "VAL/2026/0002", AssignmentStatus.Cancelled, created: new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero));
        await CaseAsync(done, "VAL/2026/0003", AssignmentStatus.Submitted, value: 9_500_000, created: new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        await CaseAsync(cancelledOnly, "VAL/2026/0004", AssignmentStatus.Cancelled);

        var m = await Svc.MapAsync(new MapQuery());

        Assert.Equal(["PR0001", "PR0002", "PR0003", "PR0004"], m.Properties.Select(p => p.Code));
        var byCode = m.Properties.ToDictionary(p => p.Code);
        Assert.Equal("open", byCode["PR0001"].State);
        Assert.True(byCode["PR0001"].Latest!.Overdue);
        // The newer case was cancelled, so the submitted one is still the one shown.
        Assert.Equal("done", byCode["PR0002"].State);
        Assert.Equal("VAL/2026/0003", byCode["PR0002"].Latest!.Number);
        Assert.Equal(9_500_000, byCode["PR0002"].Latest!.FairMarketValue);
        Assert.Equal(2, byCode["PR0002"].CaseCount);
        Assert.Equal("none", byCode["PR0003"].State);
        Assert.Null(byCode["PR0003"].Latest);
        Assert.Equal("none", byCode["PR0004"].State);

        Assert.Equal(1, m.UnmappedTotal);
        Assert.Equal("PR0005", Assert.Single(m.Unmapped).Code);
        Assert.True(m.ShowsValues);
        Assert.True(m.CanPlace);
        Assert.Equal(["HDFC"], m.Banks.Select(b => b.Code));
        Assert.Equal(none.Id, (await Svc.MapAsync(new MapQuery(Show: MapShow.NoCase))).Properties.First().Id);
        Assert.Equal(["PR0001"], (await Svc.MapAsync(new MapQuery(Show: MapShow.Open))).Properties.Select(p => p.Code));
        Assert.Equal(["PR0002"], (await Svc.MapAsync(new MapQuery(Search: "VAL/2026/0003"))).Properties.Select(p => p.Code));
    }

    [Fact]
    public async Task Bank_and_valuer_filters_keep_only_properties_with_such_a_case()
    {
        var a = await PropertyAsync("PR0001", Lat, Lng);
        var b = await PropertyAsync("PR0002", 22.7369m, 71.6534m);
        await PropertyAsync("PR0003", 22.7069m, 71.6702m);
        await CaseAsync(a, "VAL/2026/0001", AssignmentStatus.New, bank: _hdfc);
        await CaseAsync(b, "VAL/2026/0002", AssignmentStatus.New, bank: _sbi, valuer: _other);

        var sbi = await Svc.MapAsync(new MapQuery(BankId: _sbi));
        Assert.Equal(["PR0002"], sbi.Properties.Select(p => p.Code));
        Assert.Equal(["HDFC", "SBI"], sbi.Banks.Select(x => x.Code)); // options stay complete
        Assert.Equal(["PR0002"], (await Svc.MapAsync(new MapQuery(ValuerId: _other))).Properties.Select(p => p.Code));
    }

    [Fact]
    public async Task Values_are_hidden_without_valuation_access()
    {
        var p = await PropertyAsync("PR0001", Lat, Lng);
        await CaseAsync(p, "VAL/2026/0001", AssignmentStatus.Submitted, value: 8_000_000);
        Me.Denied = ["valuation.view", "properties.manage"];

        var m = await Svc.MapAsync(new MapQuery());

        Assert.False(m.ShowsValues);
        Assert.False(m.CanPlace);
        Assert.Null(m.Properties.Single().Latest!.FairMarketValue);
    }

    [Fact]
    public async Task Site_captures_are_listed_and_far_ones_flagged()
    {
        var p = await PropertyAsync("PR0001", Lat, Lng);
        var near = await CaseAsync(p, "VAL/2026/0001", AssignmentStatus.InspectionDone);
        var far = await CaseAsync(p, "VAL/2026/0002", AssignmentStatus.SiteVisitScheduled);
        Db.AddRange(
            new Inspection { AssignmentId = near.Id, StartedByName = "x", Latitude = 22.7364m, Longitude = 71.6530m, DistanceFromPropertyMetres = 30 },
            new Inspection { AssignmentId = far.Id, StartedByName = "x", Latitude = 22.999431m, Longitude = 72.510313m, DistanceFromPropertyMetres = 94_366 });
        await Db.SaveChangesAsync();

        var fixes = (await Svc.MapAsync(new MapQuery())).SiteFixes.OrderBy(f => f.Number).ToList();

        Assert.Equal(2, fixes.Count);
        Assert.False(fixes[0].Far);
        Assert.True(fixes[1].Far);
        Assert.Equal(p.Id, fixes[1].PropertyId);
    }

    [Fact]
    public async Task Nearby_lists_valuations_within_the_radius_with_rates_and_median()
    {
        var here = await PropertyAsync("PR0001", Lat, Lng);
        var close = await PropertyAsync("PR0002", 22.7369m, 71.6534m, built: 2000);            // ~100 m
        var plot = await PropertyAsync("PR0003", 22.7450m, 71.6528m, PropertyType.OpenPlot, built: null, land: 3000); // ~1 km
        var outside = await PropertyAsync("PR0004", 22.7069m, 71.6702m);                       // ~3.7 km
        await CaseAsync(here, "VAL/2026/0001", AssignmentStatus.Submitted, value: 1_000_000);
        await CaseAsync(close, "VAL/2026/0002", AssignmentStatus.Submitted, value: 8_000_000);
        await CaseAsync(plot, "VAL/2026/0003", AssignmentStatus.Submitted, value: 4_500_000);
        await CaseAsync(outside, "VAL/2026/0004", AssignmentStatus.Submitted, value: 7_000_000);
        await CaseAsync(close, "VAL/2026/0005", AssignmentStatus.Cancelled, value: 1);

        var r = await Svc.NearbyAsync(new NearbyQuery(Lat, Lng, 2, ExcludePropertyId: here.Id));

        Assert.Equal(["PR0002", "PR0003"], r.Items.Select(c => c.Code));
        Assert.InRange(r.Items[0].DistanceMetres, 60, 120);
        Assert.Equal(4000, r.Items[0].RatePerSqFt);   // 80 lakh / 2,000 sq.ft built-up
        Assert.Equal("built-up", r.Items[0].AreaBasis);
        Assert.Equal(1500, r.Items[1].RatePerSqFt);   // 45 lakh / 3,000 sq.ft land
        Assert.Equal("land", r.Items[1].AreaBasis);
        Assert.Equal(2750, r.MedianRatePerSqFt);

        var wider = await Svc.NearbyAsync(new NearbyQuery(Lat, Lng, 5, ExcludePropertyId: here.Id, Type: PropertyType.Bungalow));
        Assert.Equal(["PR0002", "PR0004"], wider.Items.Select(c => c.Code));
    }

    [Fact]
    public async Task Placing_a_property_saves_its_location_and_updates_the_distance_checks()
    {
        var p = await PropertyAsync("PR0001", null, null);
        var a = await CaseAsync(p, "VAL/2026/0001", AssignmentStatus.InspectionDone);
        Db.Add(new Inspection { AssignmentId = a.Id, StartedByName = "x", Latitude = 22.7364m, Longitude = 71.6530m });
        await Db.SaveChangesAsync();

        var r = await Svc.SetLocationAsync(p.Id, new SetLocationRequest(22.73620049m, 71.65280011m));

        Assert.True(r.IsSuccess);
        Assert.Equal(22.736200m, r.Value!.Latitude);
        Assert.Equal("open", r.Value.State);
        var i = await Db.Set<Inspection>().AsNoTracking().SingleAsync();
        Assert.InRange(i.DistanceFromPropertyMetres!.Value, 20, 40);

        Me.Denied = ["properties.manage"];
        Assert.Equal(ErrorKind.Forbidden, (await Svc.SetLocationAsync(p.Id, new SetLocationRequest(22.7m, 71.6m))).Error!.Kind);
        Me.Denied = [];
        Assert.Equal(ErrorKind.NotFound, (await Svc.SetLocationAsync(Guid.NewGuid(), new SetLocationRequest(22.7m, 71.6m))).Error!.Kind);
    }
}
