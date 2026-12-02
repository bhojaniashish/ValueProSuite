using Microsoft.AspNetCore.Mvc;
using ValuPro.Api.Security;
using ValuPro.Application.Gis;
using ValuPro.Domain.Security;

namespace ValuPro.Api.Controllers;

/// <summary>The property map: mapped properties with their latest case, site captures, nearby comparables, placing a pin.</summary>
[Route("api/gis")]
[HasPermission(Permissions.Properties.View)]
public sealed class GisController(IGisService gis) : ApiControllerBase
{
    /// <summary>Properties with a saved location (filtered), where inspectors captured their location, and properties still to place.</summary>
    [HttpGet("map")]
    [ProducesResponseType<MapData>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Map([FromQuery] MapQuery query, CancellationToken ct) => Ok(await gis.MapAsync(query, ct));

    /// <summary>Past valuations within a radius of a point, nearest first, with a rate per sq.ft.</summary>
    [HttpGet("nearby")]
    [HasPermission(Permissions.Valuation.View)]
    [ProducesResponseType<NearbyResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Nearby([FromQuery] NearbyQuery query, CancellationToken ct)
    {
        if (await ValidateAsync(query, ct) is { } invalid) return invalid;
        return Ok(await gis.NearbyAsync(query, ct));
    }

    /// <summary>Save a property's location, e.g. by dropping its pin on the map.</summary>
    [HttpPut("properties/{id:guid}/location")]
    [HasPermission(Permissions.Properties.Manage)]
    [ProducesResponseType<MapProperty>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetLocation(Guid id, SetLocationRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        return From(await gis.SetLocationAsync(id, request, ct));
    }
}
