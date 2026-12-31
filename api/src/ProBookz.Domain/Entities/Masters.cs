namespace ProBookz.Domain.Entities;

public class Department : TenantEntity
{
    public string Name { get; set; } = "";
    public Guid? HeadStaffId { get; set; }
    public string Note { get; set; } = "";
}

public class Staff : TenantEntity
{
    public string Name { get; set; } = "";
    public string Designation { get; set; } = "";
    public Guid? DepartmentId { get; set; }
    public string Nationality { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public DateOnly? DateOfBirth { get; set; }
    public DateOnly? JoiningDate { get; set; }
    /// <summary>active | left</summary>
    public string Status { get; set; } = "active";
    public DateOnly? LeavingDate { get; set; }
    public string LeavingReason { get; set; } = "";

    public string PassportNo { get; set; } = "";
    public DateOnly? PassportExpiry { get; set; }
    public string VisaNo { get; set; } = "";
    public DateOnly? VisaExpiry { get; set; }
    public string EmiratesId { get; set; } = "";
    public DateOnly? EmiratesIdExpiry { get; set; }
    public string LabourCardNo { get; set; } = "";
    public DateOnly? LabourCardExpiry { get; set; }
    public DateOnly? InsuranceExpiry { get; set; }

    public decimal Basic { get; set; }
    public decimal Housing { get; set; }
    public decimal Transport { get; set; }
    public decimal Food { get; set; }
    public decimal OtherAllowance { get; set; }
    public string OtherAllowanceLabel { get; set; } = "";
    /// <summary>wps | bank | cash</summary>
    public string PayMethod { get; set; } = "cash";
    public string BankName { get; set; } = "";
    public string Iban { get; set; } = "";
    public string WpsPersonId { get; set; } = "";
    public string WpsAgentRouting { get; set; } = "";

    public decimal AnnualLeaveDays { get; set; } = 30;
    public decimal LeaveOpeningDays { get; set; }
    public DateOnly? LeaveOpeningDate { get; set; }
    public decimal AdvanceOpening { get; set; }
    public decimal AdvanceMonthlyRecovery { get; set; }
    /// <summary>Cash the staff member holds for the business at the start.</summary>
    public decimal OpeningBalance { get; set; }
    public string Notes { get; set; } = "";
}

public class Agent : TenantEntity, IArchivable
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    /// <summary>deducted (immediate) | deferred</summary>
    public string CommissionSettlement { get; set; } = "deducted";
    public decimal OpeningPayable { get; set; }
    public decimal OpeningReceivable { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset? ArchivedAt { get; set; }
    public string ArchiveReason { get; set; } = "";
}

/// <summary>Only sorts customers together (reports, prices). Deleting a group keeps its customers.</summary>
public class CustomerGroup : TenantEntity
{
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
}

/// <summary>A person who acts for customers: a customer's PRO, or somebody who brings customers. Not a login, not a service agent.</summary>
public class Representative : TenantEntity, IArchivable
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public bool IsPro { get; set; } = true;
    public bool IsReferrer { get; set; }
    /// <summary>One PRO can act for many companies and customers.</summary>
    public List<Guid> CompanyIds { get; set; } = [];
    public List<Guid> CustomerIds { get; set; } = [];
    public string Note { get; set; } = "";
    public DateTimeOffset? ArchivedAt { get; set; }
    public string ArchiveReason { get; set; } = "";
}

public class Customer : TenantEntity, IArchivable
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public string Address { get; set; } = "";
    /// <summary>walking | bulk | credit | advance</summary>
    public string Tier { get; set; } = "walking";
    public string VatTrn { get; set; } = "";
    public bool VatApplicable { get; set; } = true;
    /// <summary>+ customer owes you, − advance held.</summary>
    public decimal OpeningBalance { get; set; }
    public decimal? CreditLimit { get; set; }
    /// <summary>warn | block</summary>
    public string CreditMode { get; set; } = "warn";
    public bool OnHold { get; set; }
    public string HoldReason { get; set; } = "";
    public Guid? GroupId { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public string ArchiveReason { get; set; } = "";
}

public class CashBook : TenantEntity, IArchivable
{
    public string Name { get; set; } = "";
    /// <summary>debit (cash/bank) | credit (card) | loan</summary>
    public string Type { get; set; } = CashBookType.Debit;
    /// <summary>Cash/bank: balance. Credit card: AVAILABLE at start. Loan: owed.</summary>
    public decimal OpeningBalance { get; set; }
    public decimal CreditLimit { get; set; }
    public bool IsCustomerCard { get; set; }
    public bool IsServiceAgentCard { get; set; }
    public int? StatementDay { get; set; }
    public int? DueDay { get; set; }
    public decimal? AlertPercent { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public string ArchiveReason { get; set; } = "";
}

public class Owner : TenantEntity, IArchivable
{
    public string Name { get; set; } = "";
    public decimal Share { get; set; }
    public decimal OpeningBalance { get; set; }
    public string Phone { get; set; } = "";
    public DateTimeOffset? ArchivedAt { get; set; }
    public string ArchiveReason { get; set; } = "";
}

public class Package : TenantEntity
{
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    public List<PackageStep> Steps { get; set; } = [];
}

public class PackageStep
{
    public string Description { get; set; } = "";
    public decimal GovFee { get; set; }
    public decimal ServiceCharge { get; set; }
}
