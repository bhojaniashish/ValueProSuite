using FluentValidation;
using ValuPro.Application.Common;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Properties;

namespace ValuPro.Application.Gis;

/// <summary>Which properties to put on the map, by the state of their latest case.</summary>
public enum MapShow
{
    All = 0,
    /// <summary>Latest case still in progress.</summary>
    Open = 1,
    /// <summary>Latest case submitted to the bank (or invoiced).</summary>
    Done = 2,
    /// <summary>No case yet.</summary>
    NoCase = 3,
}

/// <summary>Filters for the map. A bank or valuer filter keeps only properties that have a case for them.</summary>
public sealed record MapQuery(Guid? BankId = null, Guid? ValuerId = null, MapShow Show = MapShow.All, PropertyType? Type = null, string? Search = null);

/// <summary>The case shown for a property: its latest one (cancelled cases only when there is nothing else).</summary>
public sealed record MapCase(
    Guid Id, string Number, AssignmentStatus Status, CaseType CaseType, string BankShortCode, string BankColor, string ValuerName,
    DateOnly DueDate, bool Overdue, decimal? FairMarketValue, DateTimeOffset? ValuedAt);

/// <summary>A property with a saved location. <c>State</c> is "open", "done" or "none" and drives the pin colour.</summary>
public sealed record MapProperty(
    Guid Id, string Code, PropertyType Type, string OwnerName, string Address, string? City, decimal Latitude, decimal Longitude,
    decimal? LandArea, decimal? BuiltUpArea, string State, int CaseCount, MapCase? Latest);

/// <summary>Where the inspector stood when they captured the location at site, and how far that is from the saved location.</summary>
public sealed record SiteFix(
    Guid AssignmentId, string Number, Guid PropertyId, decimal Latitude, decimal Longitude, int? AccuracyMetres, int? DistanceMetres,
    bool Far, DateTimeOffset? At);

/// <summary>A property with no saved location yet; it can be placed on the map.</summary>
public sealed record UnmappedProperty(Guid Id, string Code, PropertyType Type, string OwnerName, string Address, string? City);

public sealed record MapOption(Guid Id, string Name, string? Code = null, string? Color = null);

public sealed record MapData(
    IReadOnlyList<MapProperty> Properties,
    IReadOnlyList<SiteFix> SiteFixes,
    IReadOnlyList<UnmappedProperty> Unmapped,
    int UnmappedTotal,
    IReadOnlyList<MapOption> Banks,
    IReadOnlyList<MapOption> Valuers,
    bool ShowsValues,
    bool CanPlace);

/// <summary>Past valuations around a point.</summary>
public sealed record NearbyQuery(decimal Latitude, decimal Longitude, double RadiusKm = 2, Guid? ExcludePropertyId = null, PropertyType? Type = null);

/// <summary>
/// One past valuation near the point. The rate is the fair market value over the built-up area, or over the land area
/// for open plots and agricultural land.
/// </summary>
public sealed record Comparable(
    Guid PropertyId, string Code, PropertyType Type, string Address, int DistanceMetres, Guid AssignmentId, string Number,
    DateTimeOffset ValuedAt, decimal FairMarketValue, decimal? AreaSqFt, string? AreaBasis, decimal? RatePerSqFt);

/// <summary>Comparables nearest first, with the median rate across those that have one.</summary>
public sealed record NearbyResult(double RadiusKm, IReadOnlyList<Comparable> Items, decimal? MedianRatePerSqFt);

public sealed record SetLocationRequest(decimal Latitude, decimal Longitude);

public sealed class NearbyQueryValidator : AbstractValidator<NearbyQuery>
{
    public NearbyQueryValidator()
    {
        RuleFor(x => x.Latitude).InclusiveBetween(-90m, 90m);
        RuleFor(x => x.Longitude).InclusiveBetween(-180m, 180m);
        RuleFor(x => x.RadiusKm).InclusiveBetween(0.1, 25).WithMessage("Choose a radius between 0.1 and 25 km.");
    }
}

public sealed class SetLocationRequestValidator : AbstractValidator<SetLocationRequest>
{
    public SetLocationRequestValidator()
    {
        // Same bounds as the property form: India lies roughly within 6–38°N, 68–98°E.
        RuleFor(x => x.Latitude).InclusiveBetween(6m, 38m).WithMessage("Latitude in India is between 6 and 38.");
        RuleFor(x => x.Longitude).InclusiveBetween(68m, 98m).WithMessage("Longitude in India is between 68 and 98.");
    }
}

public interface IGisService
{
    Task<MapData> MapAsync(MapQuery query, CancellationToken ct = default);
    Task<NearbyResult> NearbyAsync(NearbyQuery query, CancellationToken ct = default);
    /// <summary>Saves a property's location (dropped on the map). Needs properties.manage.</summary>
    Task<Result<MapProperty>> SetLocationAsync(Guid propertyId, SetLocationRequest request, CancellationToken ct = default);
}
