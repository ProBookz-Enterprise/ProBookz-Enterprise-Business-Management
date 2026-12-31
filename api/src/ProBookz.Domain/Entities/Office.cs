namespace ProBookz.Domain.Entities;

public class Company : TenantEntity, IArchivable
{
    public string Name { get; set; } = "";
    public Guid? CustomerId { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset? ArchivedAt { get; set; }
    public string ArchiveReason { get; set; } = "";
}

public class CompanyEmployee : TenantEntity, IArchivable
{
    public string Name { get; set; } = "";
    public Guid CompanyId { get; set; }
    public string Phone { get; set; } = "";
    public string Nationality { get; set; } = "";
    public DateTimeOffset? ArchivedAt { get; set; }
    public string ArchiveReason { get; set; } = "";
}

/// <summary>A document of a customer company or one of its employees (trade licence, visa, EID…).</summary>
public class EntityDocument : TenantEntity
{
    /// <summary>company | employee</summary>
    public string OwnerType { get; set; } = "company";
    public Guid OwnerId { get; set; }
    public string Type { get; set; } = "Other";
    public string CustomName { get; set; } = "";
    public string DocNumber { get; set; } = "";
    public DateOnly? IssueDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public string Notes { get; set; } = "";
    public Guid? FileId { get; set; }
    public bool Archived { get; set; }
    public DateOnly? ArchivedDate { get; set; }
    public string ArchivedReason { get; set; } = "";
}

/// <summary>Originals held by the office (passports, EIDs) and who has them now.</summary>
public class TrackedDocument : TenantEntity
{
    public string DocType { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public string DocNumber { get; set; } = "";
    public DateOnly ReceivedOn { get; set; }
    public string HolderType { get; set; } = "Office";
    public string HolderName { get; set; } = "Office safe";
    public string Note { get; set; } = "";
    public bool Returned { get; set; }
    public DateOnly? ReturnedOn { get; set; }
    public List<TrackedMove> Moves { get; set; } = [];
}

public class TrackedMove
{
    public DateOnly Date { get; set; }
    public string Holder { get; set; } = "";
    public string HolderType { get; set; } = "";
    public string Note { get; set; } = "";
}

public class OfficeDocument : TenantEntity
{
    public string DocType { get; set; } = "Trade licence";
    public string Number { get; set; } = "";
    public string Authority { get; set; } = "";
    public DateOnly? IssueDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public decimal RenewalCost { get; set; }
    public int RemindDays { get; set; } = 30;
    public string Note { get; set; } = "";
    public bool Archived { get; set; }
}

public class Renewal : TenantEntity
{
    public Guid DocumentId { get; set; }
    public DateOnly RenewedOn { get; set; }
    public DateOnly? OldExpiry { get; set; }
    public DateOnly NewExpiry { get; set; }
    public decimal Cost { get; set; }
    public Guid? ExpenseId { get; set; }
}

public class Rent : TenantEntity
{
    public string Property { get; set; } = "";
    public string Landlord { get; set; } = "";
    public string EjariNo { get; set; } = "";
    public decimal AnnualRent { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public int ChequesCount { get; set; } = 4;
    public decimal SecurityDeposit { get; set; }
    public decimal IncreasePercent { get; set; }
    public int RemindDays { get; set; } = 60;
    public string Note { get; set; } = "";
    public bool Archived { get; set; }
}

public class Bill : TenantEntity, IVersioned
{
    public uint RowVersion { get; set; }
    public string Name { get; set; } = "";
    public string Provider { get; set; } = "";
    public string AccountNo { get; set; } = "";
    public string Category { get; set; } = "Utilities";
    public decimal Amount { get; set; }
    /// <summary>monthly | quarterly | half_yearly | yearly</summary>
    public string Frequency { get; set; } = "monthly";
    public DateOnly NextDue { get; set; }
    public int RemindDays { get; set; } = 3;
    public Guid? CashBookId { get; set; }
    public string Note { get; set; } = "";
    public bool Archived { get; set; }
}

public class ChequeIn : TenantEntity, IVersioned
{
    public uint RowVersion { get; set; }
    public Guid CustomerId { get; set; }
    public string ChequeNo { get; set; } = "";
    public string Bank { get; set; } = "";
    public decimal Amount { get; set; }
    public DateOnly ChequeDate { get; set; }
    public DateOnly ReceivedOn { get; set; }
    public string ForInvoices { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>in_hand | deposited | cleared | bounced | returned | cancelled</summary>
    public string Status { get; set; } = "in_hand";
    public DateOnly? DepositedOn { get; set; }
    public Guid? DepositCashBookId { get; set; }
    public DateOnly? ClearedOn { get; set; }
    public Guid? PaymentId { get; set; }
    public string BounceReason { get; set; } = "";
}

public class ChequeOut : TenantEntity, IVersioned
{
    public uint RowVersion { get; set; }
    public Guid CashBookId { get; set; }
    public string ChequeNo { get; set; } = "";
    public string Payee { get; set; } = "";
    public decimal Amount { get; set; }
    public DateOnly ChequeDate { get; set; }
    public string Purpose { get; set; } = "Other";
    public string Note { get; set; } = "";
    /// <summary>issued | cleared | bounced | cancelled</summary>
    public string Status { get; set; } = "issued";
    public DateOnly? ClearedOn { get; set; }
    public Guid? ExpenseId { get; set; }
    public Guid? PaymentId { get; set; }
    public Guid? RentId { get; set; }
}

public class Reminder : TenantEntity
{
    public Guid? UserId { get; set; }
    public DateOnly Date { get; set; }
    public string Type { get; set; } = "Follow-up";
    public string Title { get; set; } = "";
    public decimal? Amount { get; set; }
    public string Note { get; set; } = "";
    public bool Done { get; set; }
}

public class StaffReminder : TenantEntity
{
    public string Message { get; set; } = "";
    public DateOnly? DueDate { get; set; }
    public bool Urgent { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public List<Guid> StaffIds { get; set; } = [];
    public List<Guid> DoneStaffIds { get; set; } = [];
    public List<StaffReminderReply> Replies { get; set; } = [];
}

public class StaffReminderReply
{
    public string Author { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

public class HubService : TenantEntity
{
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string Authority { get; set; } = "";
    public string OfficialUrl { get; set; } = "";
    public string Fees { get; set; } = "";
    public string ProcessingTime { get; set; } = "";
    public string RequiredDocs { get; set; } = "";
    public string Notes { get; set; } = "";
}

public class HubContact : TenantEntity
{
    /// <summary>vendor | service_provider | specialist</summary>
    public string Kind { get; set; } = "vendor";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Services { get; set; } = "";
    public string ContactPerson { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Whatsapp { get; set; } = "";
    public string Email { get; set; } = "";
    public string Website { get; set; } = "";
    public string Location { get; set; } = "";
    public string Commission { get; set; } = "";
    public string Discount { get; set; } = "";
    public int? Rating { get; set; }
    public string Notes { get; set; } = "";
}
