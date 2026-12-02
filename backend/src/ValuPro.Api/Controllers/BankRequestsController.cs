using Microsoft.AspNetCore.Mvc;
using ValuPro.Api.Security;
using ValuPro.Application.Assignments;
using ValuPro.Application.Portal;
using ValuPro.Domain.Security;

namespace ValuPro.Api.Controllers;

/// <summary>Requests raised by banks in the portal: the office accepts them into cases or declines them.</summary>
[Route("api/bank-requests")]
[HasPermission(Permissions.Assignments.Manage)]
public sealed class BankRequestsController(IBankRequestService requests) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<BankRequestList>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] BankRequestQuery query, CancellationToken ct) => Ok(await requests.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    [ProducesResponseType<BankRequestItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => From(await requests.GetAsync(id, ct));

    /// <summary>Create the case (valuer, fee and due date chosen here) and link the request to it.</summary>
    [HttpPost("{id:guid}/accept")]
    [ProducesResponseType<AssignmentDetail>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Accept(Guid id, SaveAssignmentRequest assignment, CancellationToken ct)
    {
        if (await ValidateAsync(assignment, ct) is { } invalid) return invalid;
        return From(await requests.AcceptAsync(id, assignment, ct));
    }

    [HttpPost("{id:guid}/decline")]
    [ProducesResponseType<BankRequestItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Decline(Guid id, DeclineRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        return From(await requests.DeclineAsync(id, request, ct));
    }
}
