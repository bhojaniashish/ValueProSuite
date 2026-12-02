using ValuPro.Domain.Assignments;
using ValuPro.Domain.Common;
using ValuPro.Domain.Properties;

namespace ValuPro.Domain.Portal;

public enum BankRequestStatus
{
    /// <summary>Waiting for the firm to accept or decline.</summary>
    Pending = 0,
    /// <summary>Accepted into a case (<see cref="BankRequest.AssignmentId"/>).</summary>
    Accepted = 1,
    Declined = 2,
    /// <summary>Taken back by the bank before the firm decided.</summary>
    Withdrawn = 3,
}

/// <summary>
/// A valuation asked for by a bank user through the portal. The firm checks it, then accepts it into a case
/// (choosing the valuer and fee) or declines it with a reason.
/// </summary>
public class BankRequest : TenantEntity
{
    /// <summary>REQ/2026/0001, per firm and year.</summary>
    public required string Number { get; set; }
    public BankRequestStatus Status { get; set; } = BankRequestStatus.Pending;

    public Guid BankId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid RaisedById { get; set; }
    public required string RaisedByName { get; set; }

    public CaseType CaseType { get; set; } = CaseType.Valuation;
    public string? Purpose { get; set; }
    /// <summary>The bank's loan or file number.</summary>
    public string? BankReference { get; set; }

    public required string ApplicantName { get; set; }
    public string? ApplicantPhone { get; set; }

    public PropertyType? PropertyType { get; set; }
    public required string PropertyAddress { get; set; }
    public string? City { get; set; }
    public string? Pincode { get; set; }

    /// <summary>When the bank would like the report.</summary>
    public DateOnly? NeededBy { get; set; }
    /// <summary>Who at the branch to call about this, if not the person who raised it.</summary>
    public string? ContactName { get; set; }
    public string? ContactPhone { get; set; }
    public string? Remarks { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecidedByName { get; set; }
    public string? DeclineReason { get; set; }
    public Guid? AssignmentId { get; set; }
}
