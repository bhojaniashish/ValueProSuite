using Microsoft.AspNetCore.Mvc;
using ValuPro.Api.Security;
using ValuPro.Application.Common;
using ValuPro.Application.Portal;
using ValuPro.Domain.Security;

namespace ValuPro.Api.Controllers;

/// <summary>The bank portal: bank staff see their bank's (or branch's) cases, signed reports, requests and invoices.</summary>
[Route("api/portal")]
[HasPermission(Permissions.Portal.Use)]
public sealed class PortalController(IPortalService portal) : ApiControllerBase
{
    [HttpGet("summary")]
    [ProducesResponseType<PortalSummary>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Summary(CancellationToken ct) => From(await portal.SummaryAsync(ct));

    [HttpGet("cases")]
    [ProducesResponseType<PagedResult<PortalCaseItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Cases([FromQuery] PortalCaseQuery query, CancellationToken ct) => From(await portal.CasesAsync(query, ct));

    [HttpGet("cases/{id:guid}")]
    [ProducesResponseType<PortalCaseDetail>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Case(Guid id, CancellationToken ct) => From(await portal.CaseAsync(id, ct));

    /// <summary>A signed report; shown in the browser unless ?download=true.</summary>
    [HttpGet("reports/{fileId:guid}")]
    public async Task<IActionResult> Report(Guid fileId, [FromQuery] bool download, CancellationToken ct) =>
        Pdf(await portal.ReportAsync(fileId, ct), download);

    [HttpGet("requests")]
    [ProducesResponseType<IReadOnlyList<BankRequestItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Requests(CancellationToken ct) => From(await portal.RequestsAsync(ct));

    [HttpPost("requests")]
    [ProducesResponseType<BankRequestItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Raise(SaveBankRequest request, CancellationToken ct)
    {
        if (await ValidateAsync(request, ct) is { } invalid) return invalid;
        return From(await portal.RaiseAsync(request, ct));
    }

    [HttpPost("requests/{id:guid}/withdraw")]
    [ProducesResponseType<BankRequestItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Withdraw(Guid id, CancellationToken ct) => From(await portal.WithdrawAsync(id, ct));

    [HttpGet("invoices")]
    [ProducesResponseType<PortalInvoices>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Invoices(CancellationToken ct) => From(await portal.InvoicesAsync(ct));

    [HttpGet("invoices/{id:guid}/pdf")]
    public async Task<IActionResult> InvoicePdf(Guid id, [FromQuery] bool download, CancellationToken ct) =>
        Pdf(await portal.InvoicePdfAsync(id, ct), download);

    private IActionResult Pdf(Result<PortalFile> r, bool download)
    {
        if (!r.IsSuccess) return Problem(r.Error!);
        Response.Headers.CacheControl = "private, no-store";
        return download ? File(r.Value!.Content, "application/pdf", r.Value.FileName) : File(r.Value!.Content, "application/pdf");
    }
}
