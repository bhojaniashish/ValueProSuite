using FluentValidation;
using ValuPro.Application.Assignments;
using ValuPro.Application.Common;
using ValuPro.Domain.Assignments;
using ValuPro.Domain.Billing;
using ValuPro.Domain.Portal;
using ValuPro.Domain.Properties;

namespace ValuPro.Application.Portal;

// ======================= what bank staff see =======================

public sealed record PortalBranch(Guid Id, string Name, string? City);

/// <summary>Who is signed in to the portal and what they may see.</summary>
public sealed record PortalMe(
    string FirmName, string? FirmPhone, string? FirmEmail,
    Guid BankId, string BankName, string BankShortCode, string BankColor,
    Guid? BranchId, string? BranchName,
    /// <summary>Branches a request can be raised for: just theirs, or all of the bank's.</summary>
    IReadOnlyList<PortalBranch> Branches);

/// <summary>
/// One case as the bank sees it: stage, dates and who is visiting, but no internal notes, reviewer or fee.
/// </summary>
public sealed record PortalCaseItem(
    Guid Id, string Number, CaseType CaseType, string? BankReference, string ApplicantName, string PropertySummary, string? BranchName,
    AssignmentStatus Status, DateOnly DueDate, bool Overdue, string ValuerName, DateTimeOffset? SiteVisitAt,
    DateTimeOffset? SubmittedAt, bool HasReport, DateTimeOffset CreatedAt);

public sealed record PortalStep(AssignmentStatus Status, DateTimeOffset? At);

/// <summary>A milestone on the case (created, visit booked, inspected, report sent…). Never internal notes.</summary>
public sealed record PortalEvent(DateTimeOffset At, string Title);

public sealed record PortalReport(Guid FileId, int Number, DateTimeOffset GeneratedAt, string? SignedByName, decimal FairMarketValue,
    /// <summary>The certificate name when the PDF carries a digital signature (DSC).</summary>
    string? DigitallySignedBy = null);

public sealed record PortalCaseDetail(
    PortalCaseItem Case, string? Purpose, string? RequestNumber, IReadOnlyList<PortalStep> Steps, IReadOnlyList<PortalEvent> Events,
    IReadOnlyList<PortalReport> Reports);

public enum PortalCaseShow { Open = 0, Done = 1, All = 2 }

public sealed record PortalCaseQuery(PortalCaseShow Show = PortalCaseShow.Open, string? Search = null, int Page = 1, int PageSize = 20);

public sealed record PortalInvoice(
    Guid Id, string Number, DateOnly InvoiceDate, DateOnly DueDate, decimal Total, decimal Received, decimal Tds, decimal Outstanding,
    PaymentState State, IReadOnlyList<string> Cases);

public sealed record PortalInvoices(decimal Outstanding, int OverdueCount, IReadOnlyList<PortalInvoice> Items);

public sealed record PortalSummary(
    PortalMe Me, int Open, int DueThisWeek, int Overdue, int SubmittedLast30Days, int PendingRequests, decimal Outstanding, int OverdueInvoices,
    IReadOnlyList<PortalCaseItem> RecentReports, IReadOnlyList<PortalCaseItem> Upcoming);

public sealed record PortalFile(Stream Content, string FileName);

// ======================= requests =======================

/// <summary>A request as both sides see it. The office also sees the bank code and colour.</summary>
public sealed record BankRequestItem(
    Guid Id, string Number, BankRequestStatus Status, Guid BankId, string BankShortCode, string BankColor, Guid? BranchId, string? BranchName,
    string RaisedByName, DateTimeOffset RaisedAt, CaseType CaseType, string? Purpose, string? BankReference,
    string ApplicantName, string? ApplicantPhone, PropertyType? PropertyType, string PropertyAddress, string? City, string? Pincode,
    DateOnly? NeededBy, string? ContactName, string? ContactPhone, string? Remarks,
    DateTimeOffset? DecidedAt, string? DecidedByName, string? DeclineReason, Guid? AssignmentId, string? AssignmentNumber);

public sealed record SaveBankRequest(
    Guid? BranchId, CaseType CaseType, string? Purpose, string? BankReference, string ApplicantName, string? ApplicantPhone,
    PropertyType? PropertyType, string PropertyAddress, string? City, string? Pincode, DateOnly? NeededBy,
    string? ContactName, string? ContactPhone, string? Remarks);

public sealed record BankRequestQuery(BankRequestStatus? Status = BankRequestStatus.Pending, Guid? BankId = null, string? Search = null);

public sealed record BankRequestCounts(int Pending, int Accepted, int Declined, int Withdrawn);

public sealed record BankRequestList(BankRequestCounts Counts, IReadOnlyList<BankRequestItem> Items);

public sealed record DeclineRequest(string Reason);

public sealed class SaveBankRequestValidator : AbstractValidator<SaveBankRequest>
{
    public SaveBankRequestValidator()
    {
        RuleFor(x => x.CaseType).IsInEnum();
        RuleFor(x => x.PropertyType).IsInEnum().When(x => x.PropertyType is not null);
        RuleFor(x => x.Purpose).MaximumLength(100);
        RuleFor(x => x.BankReference).MaximumLength(60);
        RuleFor(x => x.ApplicantName).NotEmpty().WithMessage("Enter the applicant's name.").MaximumLength(150);
        RuleFor(x => x.ApplicantPhone).MaximumLength(20).Matches(@"^[0-9 +()-]*$").WithMessage("Use digits and spaces only.");
        RuleFor(x => x.PropertyAddress).NotEmpty().WithMessage("Enter the property address.").MaximumLength(500);
        RuleFor(x => x.City).MaximumLength(80);
        RuleFor(x => x.Pincode).Matches(@"^\d{6}$").WithMessage("A pincode has 6 digits.").When(x => !string.IsNullOrWhiteSpace(x.Pincode));
        RuleFor(x => x.ContactName).MaximumLength(150);
        RuleFor(x => x.ContactPhone).MaximumLength(20).Matches(@"^[0-9 +()-]*$").WithMessage("Use digits and spaces only.");
        RuleFor(x => x.Remarks).MaximumLength(1000);
    }
}

public sealed class DeclineRequestValidator : AbstractValidator<DeclineRequest>
{
    public DeclineRequestValidator() =>
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why, so the bank knows what to do next.").MaximumLength(500);
}

/// <summary>The bank portal. Every call is limited to the signed-in user's bank (and branch, if set).</summary>
public interface IPortalService
{
    Task<Result<PortalSummary>> SummaryAsync(CancellationToken ct = default);
    Task<Result<PagedResult<PortalCaseItem>>> CasesAsync(PortalCaseQuery query, CancellationToken ct = default);
    Task<Result<PortalCaseDetail>> CaseAsync(Guid id, CancellationToken ct = default);
    /// <summary>A final (signed) report of one of their cases.</summary>
    Task<Result<PortalFile>> ReportAsync(Guid fileId, CancellationToken ct = default);

    Task<Result<IReadOnlyList<BankRequestItem>>> RequestsAsync(CancellationToken ct = default);
    Task<Result<BankRequestItem>> RaiseAsync(SaveBankRequest request, CancellationToken ct = default);
    Task<Result<BankRequestItem>> WithdrawAsync(Guid id, CancellationToken ct = default);

    Task<Result<PortalInvoices>> InvoicesAsync(CancellationToken ct = default);
    Task<Result<PortalFile>> InvoicePdfAsync(Guid id, CancellationToken ct = default);
}

/// <summary>The firm's side: requests from banks, accepted into cases or declined.</summary>
public interface IBankRequestService
{
    Task<BankRequestList> ListAsync(BankRequestQuery query, CancellationToken ct = default);
    Task<Result<BankRequestItem>> GetAsync(Guid id, CancellationToken ct = default);
    /// <summary>Creates the case from the (possibly edited) details and links the request to it.</summary>
    Task<Result<AssignmentDetail>> AcceptAsync(Guid id, SaveAssignmentRequest assignment, CancellationToken ct = default);
    Task<Result<BankRequestItem>> DeclineAsync(Guid id, DeclineRequest request, CancellationToken ct = default);
}
