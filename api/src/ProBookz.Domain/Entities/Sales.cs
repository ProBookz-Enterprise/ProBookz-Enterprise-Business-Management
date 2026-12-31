namespace ProBookz.Domain.Entities;

/// <summary>One transaction line: a bulk/quick entry or one line of an invoice. All balances are computed from these.</summary>
public class Record : TenantEntity, ISoftDelete
{
    public string Kind { get; set; } = RecordKind.Entry;
    public string TxnNo { get; set; } = "";
    public DateTimeOffset SubmitDate { get; set; } = DateTimeOffset.UtcNow;
    public DateOnly Date { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? StaffId { get; set; }
    public string Application { get; set; } = "";
    public string ApplicationNo { get; set; } = "";
    /// <summary>Government fee.</summary>
    public decimal Amount { get; set; }
    /// <summary>Where the government fee was paid from.</summary>
    public Guid? CashBookId { get; set; }
    public Guid? AgentId { get; set; }
    public decimal CusDiscount { get; set; }
    public decimal ServiceCharge { get; set; }
    public decimal VatAmount { get; set; }
    public decimal AgentCommission { get; set; }
    public decimal AgentFee { get; set; }
    public string Status { get; set; } = RecordStatus.CfoApproved;
    public string RejectReason { get; set; } = "";
    public Guid? InvoiceId { get; set; }
    public Guid? InvoiceLineId { get; set; }
    /// <summary>Only for invoice lines: pending | completed. Profit is recognised when completed.</summary>
    public string? WorkStatus { get; set; }
    public DateOnly? CompletedOn { get; set; }
    public DateOnly? DueDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    /// <summary>The agent's settlement when it was changed later (deducted | deferred). Null = the agent's present setting. Keeps old balances as they were.</summary>
    public string? AgentSettlement { get; set; }
    /// <summary>The service of the list that the amount and name lead to (RuleService). Null when automatic rules are off.</summary>
    public Guid? ServiceItemId { get; set; }
    /// <summary>JSON: the rules and values used when the entry was saved, and who changed them with which reason. Never worked out again.</summary>
    public string RuleSnapshot { get; set; } = "";
    /// <summary>The employee of the customer's company this work is for.</summary>
    public Guid? BeneficiaryId { get; set; }
    /// <summary>The customer's PRO for this work.</summary>
    public Guid? RepresentativeId { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public class Invoice : TenantEntity, ISoftDelete
{
    public string Kind { get; set; } = InvoiceKind.Invoice;
    public string No { get; set; } = "";
    public string Status { get; set; } = InvoiceStatus.Open;
    public DateOnly Date { get; set; }
    public Guid? CustomerId { get; set; }
    public string WalkIn { get; set; } = "";
    public Guid? StaffId { get; set; }
    public Guid? EnquiryId { get; set; }
    public bool VatApplicable { get; set; } = true;
    public bool VatInclusive { get; set; }
    public decimal VatRate { get; set; } = 5;
    public string Note { get; set; } = "";
    public DateOnly? DueDate { get; set; }
    public Guid? FromQuoteId { get; set; }
    public Guid? ConvertedToId { get; set; }
    public decimal ServiceSubtotal { get; set; }
    public decimal GovSubtotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal Vat { get; set; }
    public decimal Total { get; set; }
    /// <summary>Settings version at issue: an old document keeps the business name and wording it was issued with.</summary>
    public int SettingsVersion { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public List<InvoiceLine> Lines { get; set; } = [];
}

public class InvoiceLine : TenantEntity
{
    public Guid InvoiceId { get; set; }
    public int Position { get; set; }
    public string Description { get; set; } = "";
    public string ApplicationNo { get; set; } = "";
    public decimal Qty { get; set; } = 1;
    public decimal GovFee { get; set; }
    /// <summary>Net of VAT.</summary>
    public decimal ServiceFee { get; set; }
    /// <summary>Net of VAT.</summary>
    public decimal Discount { get; set; }
    public decimal Vat { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public DateOnly? DueDate { get; set; }
}

public class Enquiry : TenantEntity
{
    public string No { get; set; } = "";
    public DateOnly Date { get; set; }
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public string Service { get; set; } = "";
    public string Source { get; set; } = "Walk-in";
    /// <summary>new | contacted | quoted | won | lost</summary>
    public string Status { get; set; } = "new";
    public DateOnly? FollowUp { get; set; }
    public string Notes { get; set; } = "";
}
