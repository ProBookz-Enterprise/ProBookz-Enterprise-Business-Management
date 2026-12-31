namespace ProBookz.Domain.Entities;

/// <summary>Money moving between two parties (customer, agent, cash book, staff, partner).</summary>
public class Payment : TenantEntity, ISoftDelete, IVersioned
{
    public uint RowVersion { get; set; }
    public string No { get; set; } = "";
    public DateOnly Date { get; set; }
    public string FromType { get; set; } = PartyType.Customer;
    public Guid FromId { get; set; }
    public string ToType { get; set; } = PartyType.CashBook;
    public Guid ToId { get; set; }
    public decimal Amount { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset? DeletedAt { get; set; }
    public List<PaymentAllocation> Allocations { get; set; } = [];
}

/// <summary>Part of a customer payment applied to a specific invoice or entry. The rest is applied oldest-first.</summary>
public class PaymentAllocation : TenantEntity
{
    public Guid PaymentId { get; set; }
    /// <summary>Invoice id or (for entries without invoice) record id.</summary>
    public Guid TargetId { get; set; }
    public decimal Amount { get; set; }
}

public class Expense : TenantEntity, ISoftDelete, IVersioned
{
    public uint RowVersion { get; set; }
    public string Type { get; set; } = ExpenseType.Expense;
    public DateOnly Date { get; set; }
    public string Category { get; set; } = "Other";
    /// <summary>Total paid, including VAT.</summary>
    public decimal Amount { get; set; }
    public string PaidFromType { get; set; } = PartyType.CashBook;
    public Guid PaidFromId { get; set; }
    public string Note { get; set; } = "";
    public Guid? OwnerId { get; set; }
    /// <summary>advance | salary</summary>
    public string? HrKind { get; set; }
    public Guid? HrStaffId { get; set; }
    public decimal VatAmount { get; set; }
    public string SupplierTrn { get; set; } = "";
    public string SupplierBillNo { get; set; } = "";
    public decimal AdvanceRecovered { get; set; }
    public Guid? LoanId { get; set; }
    public Guid? PayrollLineId { get; set; }
    public Guid? CommissionGroupId { get; set; }
    public Guid? BillId { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public class Adjustment : TenantEntity, IVersioned
{
    public uint RowVersion { get; set; }
    public string AdjNo { get; set; } = "";
    public DateOnly Date { get; set; }
    /// <summary>cashBook | agent</summary>
    public string AccountType { get; set; } = PartyType.CashBook;
    public Guid AccountId { get; set; }
    public decimal Amount { get; set; }
    public string Category { get; set; } = "";
    public string Reason { get; set; } = "";
    /// <summary>pending | approved | rejected</summary>
    public string Status { get; set; } = "pending";
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public string DecisionNote { get; set; } = "";
    public Guid? ReconciliationId { get; set; }
}

public class Reconciliation : TenantEntity
{
    public DateOnly Date { get; set; }
    public string AccountType { get; set; } = PartyType.CashBook;
    public Guid AccountId { get; set; }
    public decimal SystemBalance { get; set; }
    public decimal ActualBalance { get; set; }
    public decimal Variance { get; set; }
    public string Note { get; set; } = "";
    /// <summary>null | investigating | resolved</summary>
    public string? ResolutionStatus { get; set; }
    public string ResolutionNote { get; set; } = "";
}

public class CardStatement : TenantEntity
{
    public Guid CashBookId { get; set; }
    public DateOnly StatementDate { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public decimal MinimumDue { get; set; }
}

public class LoanDetail : TenantEntity
{
    public Guid CashBookId { get; set; }
    public string Lender { get; set; } = "";
    public decimal LoanAmount { get; set; }
    public DateOnly? StartDate { get; set; }
    public decimal InterestRate { get; set; }
    public decimal Installment { get; set; }
    public int? DueDay { get; set; }
    public Guid? PayFromCashBookId { get; set; }
    public int RemindDays { get; set; } = 5;
}

public class BankLine : TenantEntity, IVersioned
{
    public uint RowVersion { get; set; }
    public Guid CashBookId { get; set; }
    public DateOnly Date { get; set; }
    public string Description { get; set; } = "";
    /// <summary>Money in +, money out −.</summary>
    public decimal Amount { get; set; }
    /// <summary>payment | expense | record</summary>
    public string? MatchType { get; set; }
    public Guid? MatchId { get; set; }
    public string MatchLabel { get; set; } = "";
}

public class VatReturn : TenantEntity
{
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public decimal Output { get; set; }
    public decimal Input { get; set; }
    public decimal Net { get; set; }
    public DateOnly? FiledOn { get; set; }
    public DateOnly? PaidOn { get; set; }
    public string Reference { get; set; } = "";
    public string Note { get; set; } = "";
}

/// <summary>Staff / PRO commission on the customers they brought.</summary>
public class ReferralGroup : TenantEntity
{
    public string Name { get; set; } = "";
    /// <summary>Who earns the commission (staff name or PRO).</summary>
    public string To { get; set; } = "";
    public string ReferrerType { get; set; } = "Staff";
    /// <summary>The PRO or referrer from the list. Empty for staff and for groups made before that list existed.</summary>
    public Guid? RepresentativeId { get; set; }
    public DateOnly? From { get; set; }
    /// <summary>fixed | percent</summary>
    public string Type { get; set; } = "fixed";
    public decimal PerEntry { get; set; }
    public decimal Percent { get; set; }
    public List<Guid> CustomerIds { get; set; } = [];
}
