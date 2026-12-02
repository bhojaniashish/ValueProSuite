using Microsoft.EntityFrameworkCore;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Common;
using ValuPro.Application.Gis;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Banks;
using ValuPro.Domain.Inspections;
using ValuPro.Domain.Properties;
using ValuPro.Domain.Security;
using ValuPro.Domain.Valuations;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.Infrastructure.Gis;

/// <summary>
/// The property map: every property with a saved location, coloured by its latest case, where inspectors actually stood,
/// past valuations nearby for comparison, and placing unmapped properties by dropping a pin.
/// </summary>
public sealed class GisService(AppDbContext db, ICurrentUser me, TimeProvider clock) : IGisService
{
    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);
    private const int UnmappedListSize = 50;
    private const int NearbyLimit = 50;

    private sealed record CaseRow(
        Guid Id, Guid PropertyId, string Number, AssignmentStatus Status, CaseType CaseType, Guid BankId, Guid ValuerId,
        DateOnly DueDate, DateTimeOffset CreatedAt);

    private sealed record PropRow(
        Guid Id, string Code, PropertyType Type, string OwnerName, string Address, string? City, decimal? Latitude, decimal? Longitude,
        decimal? LandArea, decimal? BuiltUpArea, DateTimeOffset CreatedAt);

    public async Task<MapData> MapAsync(MapQuery query, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(India).DateTime);
        var showsValues = me.HasPermission(Permissions.Valuation.View);

        var props = db.Set<Property>().AsNoTracking();
        if (query.Type is { } type) props = props.Where(p => p.Type == type);
        var rows = await props
            .Select(p => new PropRow(p.Id, p.Code, p.Type, p.OwnerName, p.Address, p.City, p.Latitude, p.Longitude, p.LandArea, p.BuiltUpArea, p.CreatedAt))
            .ToListAsync(ct);

        var cases = await db.Set<Assignment>().AsNoTracking().Where(a => a.PropertyId != null)
            .Select(a => new CaseRow(a.Id, a.PropertyId!.Value, a.Number, a.Status, a.CaseType, a.BankId, a.ValuerId, a.DueDate, a.CreatedAt))
            .ToListAsync(ct);
        var banks = await db.Set<Bank>().IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking()
            .Select(b => new { b.Id, b.Name, b.ShortCode, b.BrandColor }).ToDictionaryAsync(b => b.Id, ct);
        var people = await db.Users.AsNoTracking().Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        // Filter options come from all cases, so choosing a bank never hides the other banks from the list.
        var bankOptions = cases.Select(c => c.BankId).Distinct().Where(banks.ContainsKey)
            .Select(id => new MapOption(id, banks[id].Name, banks[id].ShortCode, banks[id].BrandColor)).OrderBy(o => o.Code).ToList();
        var valuerOptions = cases.Select(c => c.ValuerId).Distinct()
            .Select(id => new MapOption(id, people.GetValueOrDefault(id) ?? "—")).OrderBy(o => o.Name).ToList();

        var filtered = cases.Where(c => (query.BankId is null || c.BankId == query.BankId) && (query.ValuerId is null || c.ValuerId == query.ValuerId));
        var byProperty = filtered.GroupBy(c => c.PropertyId).ToDictionary(g => g.Key, g => g.ToList());
        var caseFilter = query.BankId is not null || query.ValuerId is not null;

        var latest = byProperty.ToDictionary(kv => kv.Key, kv => Latest(kv.Value));
        var latestIds = latest.Values.Select(c => c.Id).ToList();
        var values = showsValues
            ? await db.Set<Valuation>().AsNoTracking().Where(v => latestIds.Contains(v.AssignmentId))
                .Select(v => new { v.AssignmentId, v.FairMarketValue, v.ValuedAt }).ToDictionaryAsync(v => v.AssignmentId, ct)
            : [];

        MapCase ToCase(CaseRow c)
        {
            var bank = banks.GetValueOrDefault(c.BankId);
            var v = values.GetValueOrDefault(c.Id);
            return new MapCase(c.Id, c.Number, c.Status, c.CaseType, bank?.ShortCode ?? "—", bank?.BrandColor ?? "#8a94a6",
                people.GetValueOrDefault(c.ValuerId) ?? "—", c.DueDate, AssignmentWorkflow.IsOpen(c.Status) && c.DueDate < today,
                v?.FairMarketValue, v?.ValuedAt);
        }

        var search = query.Search?.Trim();
        bool Matches(PropRow p) => string.IsNullOrEmpty(search)
            || p.Code.Contains(search, StringComparison.OrdinalIgnoreCase)
            || p.OwnerName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || p.Address.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (p.City?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (byProperty.GetValueOrDefault(p.Id)?.Any(c => c.Number.Contains(search, StringComparison.OrdinalIgnoreCase)) ?? false);

        var mapped = new List<MapProperty>();
        foreach (var p in rows.Where(r => r.Latitude is not null && r.Longitude is not null))
        {
            if (caseFilter && !byProperty.ContainsKey(p.Id)) continue;
            if (!Matches(p)) continue;
            var last = latest.GetValueOrDefault(p.Id);
            var state = StateOf(last);
            if (query.Show switch { MapShow.Open => state != "open", MapShow.Done => state != "done", MapShow.NoCase => state != "none", _ => false })
                continue;
            mapped.Add(new MapProperty(p.Id, p.Code, p.Type, p.OwnerName, p.Address, p.City, p.Latitude!.Value, p.Longitude!.Value,
                p.LandArea, p.BuiltUpArea, state, byProperty.GetValueOrDefault(p.Id)?.Count ?? 0, last is null ? null : ToCase(last)));
        }

        // Where the inspector captured the location, for the cases of the properties on the map.
        var shownIds = mapped.Select(m => m.Id).ToHashSet();
        var shownCases = filtered.Where(c => shownIds.Contains(c.PropertyId)).ToDictionary(c => c.Id);
        var caseIds = shownCases.Keys.ToList();
        var fixes = (await db.Set<Inspection>().AsNoTracking()
                .Where(i => caseIds.Contains(i.AssignmentId) && i.Latitude != null && i.Longitude != null)
                .Select(i => new { i.AssignmentId, i.Latitude, i.Longitude, i.AccuracyMetres, i.DistanceFromPropertyMetres, i.LocatedAt })
                .ToListAsync(ct))
            .Select(i => new SiteFix(i.AssignmentId, shownCases[i.AssignmentId].Number, shownCases[i.AssignmentId].PropertyId, i.Latitude!.Value,
                i.Longitude!.Value, i.AccuracyMetres, i.DistanceFromPropertyMetres, i.DistanceFromPropertyMetres > InspectionRules.FarFromPropertyMetres,
                i.LocatedAt))
            .ToList();

        var unmapped = rows.Where(r => r.Latitude is null || r.Longitude is null).Where(Matches)
            .Where(r => !caseFilter || byProperty.ContainsKey(r.Id)).OrderByDescending(r => r.CreatedAt).ToList();

        return new MapData(
            mapped.OrderBy(m => m.Code, StringComparer.Ordinal).ToList(),
            fixes,
            unmapped.Take(UnmappedListSize).Select(r => new UnmappedProperty(r.Id, r.Code, r.Type, r.OwnerName, r.Address, r.City)).ToList(),
            unmapped.Count,
            bankOptions,
            valuerOptions,
            showsValues,
            me.HasPermission(Permissions.Properties.Manage));
    }

    public async Task<NearbyResult> NearbyAsync(NearbyQuery q, CancellationToken ct = default)
    {
        // A box around the point narrows it down in SQL; the exact distance is worked out here.
        var dLat = (decimal)(q.RadiusKm / 111.32);
        var cos = Math.Max(0.01, Math.Cos((double)q.Latitude * Math.PI / 180));
        var dLng = (decimal)(q.RadiusKm / (111.32 * cos));
        var (minLat, maxLat, minLng, maxLng) = (q.Latitude - dLat, q.Latitude + dLat, q.Longitude - dLng, q.Longitude + dLng);

        var props = db.Set<Property>().AsNoTracking()
            .Where(p => p.Latitude != null && p.Longitude != null && p.Latitude >= minLat && p.Latitude <= maxLat && p.Longitude >= minLng && p.Longitude <= maxLng);
        if (q.ExcludePropertyId is { } ex) props = props.Where(p => p.Id != ex);
        if (q.Type is { } type) props = props.Where(p => p.Type == type);

        var rows = await (from p in props
                          join a in db.Set<Assignment>() on p.Id equals a.PropertyId
                          join v in db.Set<Valuation>() on a.Id equals v.AssignmentId
                          where a.Status != AssignmentStatus.Cancelled && v.FairMarketValue > 0
                          select new
                          {
                              p.Id, p.Code, p.Type, p.Address, Lat = p.Latitude!.Value, Lng = p.Longitude!.Value, p.LandArea, p.BuiltUpArea,
                              AssignmentId = a.Id, a.Number, v.ValuedAt, v.FairMarketValue,
                          }).AsNoTracking().ToListAsync(ct);

        var radiusMetres = q.RadiusKm * 1000;
        var items = rows
            .Select(r =>
            {
                var landOnly = r.Type is PropertyType.OpenPlot or PropertyType.AgriculturalLand;
                var area = landOnly ? r.LandArea : r.BuiltUpArea ?? r.LandArea;
                var basis = area is null ? null : landOnly || r.BuiltUpArea is null ? "land" : "built-up";
                var rate = area is > 0 ? Math.Round(r.FairMarketValue / area.Value, 0) : (decimal?)null;
                return new Comparable(r.Id, r.Code, r.Type, r.Address, InspectionRules.DistanceMetres(q.Latitude, q.Longitude, r.Lat, r.Lng),
                    r.AssignmentId, r.Number, r.ValuedAt, r.FairMarketValue, area, basis, rate);
            })
            .Where(c => c.DistanceMetres <= radiusMetres)
            .OrderBy(c => c.DistanceMetres).ThenByDescending(c => c.ValuedAt)
            .Take(NearbyLimit)
            .ToList();

        return new NearbyResult(q.RadiusKm, items, Median(items.Where(c => c.RatePerSqFt is not null).Select(c => c.RatePerSqFt!.Value).ToList()));
    }

    public async Task<Result<MapProperty>> SetLocationAsync(Guid propertyId, SetLocationRequest request, CancellationToken ct = default)
    {
        if (!me.HasPermission(Permissions.Properties.Manage)) return Error.Forbidden("You can't change property locations.");
        var p = await db.Set<Property>().FirstOrDefaultAsync(x => x.Id == propertyId, ct);
        if (p is null) return Error.NotFound("Property not found.");

        p.Latitude = Math.Round(request.Latitude, 6);
        p.Longitude = Math.Round(request.Longitude, 6);

        // The "how far was the inspector" checks compare against this location, so they follow it.
        var caseIds = db.Set<Assignment>().Where(a => a.PropertyId == propertyId).Select(a => a.Id);
        foreach (var i in await db.Set<Inspection>().Where(i => caseIds.Contains(i.AssignmentId) && i.Latitude != null && i.Longitude != null).ToListAsync(ct))
            i.DistanceFromPropertyMetres = InspectionRules.DistanceMetres(i.Latitude!.Value, i.Longitude!.Value, p.Latitude.Value, p.Longitude.Value);
        foreach (var ph in await db.Set<AssignmentPhoto>().Where(x => caseIds.Contains(x.AssignmentId) && x.Latitude != null && x.Longitude != null).ToListAsync(ct))
            ph.DistanceFromPropertyMetres = InspectionRules.DistanceMetres(ph.Latitude!.Value, ph.Longitude!.Value, p.Latitude.Value, p.Longitude.Value);

        await db.SaveChangesAsync(ct);

        var data = await MapAsync(new MapQuery(Search: p.Code), ct);
        return data.Properties.FirstOrDefault(m => m.Id == propertyId) is { } placed ? placed : Error.NotFound("Property not found.");
    }

    /// <summary>The newest case that wasn't cancelled; a cancelled one only when that is all there is.</summary>
    private static CaseRow Latest(List<CaseRow> cases) =>
        cases.OrderBy(c => c.Status == AssignmentStatus.Cancelled).ThenByDescending(c => c.CreatedAt).First();

    private static string StateOf(CaseRow? c) => c switch
    {
        null => "none",
        { Status: AssignmentStatus.Cancelled } => "none",
        _ when AssignmentWorkflow.IsOpen(c.Status) => "open",
        _ => "done",
    };

    private static decimal? Median(List<decimal> xs)
    {
        if (xs.Count == 0) return null;
        xs.Sort();
        var mid = xs.Count / 2;
        return xs.Count % 2 == 1 ? xs[mid] : Math.Round((xs[mid - 1] + xs[mid]) / 2, 0);
    }
}
