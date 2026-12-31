namespace ProBookz.Domain.Entities;

/// <summary>One transaction line: a bulk/quick entry or one line of an invoice. All balances are computed from these.</summary>
public class Record : TenantEntity, ISoftDelete, IVersioned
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
    /// <summary>When and by whom each decision was made. Empty for entries that needed no approval and for decisions made before P03.</summary>
    public DateTimeOffset? ManagerApprovedAt { get; set; }
    public Guid? ManagerApprovedBy { get; set; }
    public DateTimeOffset? FinalApprovedAt { get; set; }
    public Guid? FinalApprovedBy { get; set; }
    public DateTimeOffset? RejectedAt { get; set; }
    public Guid? RejectedBy { get; set; }
    /// <summary>The bulk entry save that made this row.</summary>
    public Guid? BatchId { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public uint RowVersion { get; set; }

    // ---------- states: pending → manager_approved → cfo_approved (locked); rejected from any of them; restored or reopened = back to the start ----------

    /// <summary>One step further: first the manager's approval, then the final one.</summary>
    public void Approve(Guid? user, DateTimeOffset now)
    {
        if (Status == RecordStatus.Pending) (Status, ManagerApprovedAt, ManagerApprovedBy) = (RecordStatus.ManagerApproved, now, user);
        else if (Status == RecordStatus.ManagerApproved) (Status, FinalApprovedAt, FinalApprovedBy) = (RecordStatus.CfoApproved, now, user);
        else throw new InvalidOperationException("Nothing to approve.");
    }

    public void Reject(Guid? user, DateTimeOffset now, string reason) => (Status, RejectReason, RejectedAt, RejectedBy) = (RecordStatus.Rejected, reason, now, user);

    /// <summary>A rejected entry starts again; earlier approvals do not count any more (the audit log keeps them).</summary>
    public void Restore(string status)
    {
        (Status, RejectReason, RejectedAt, RejectedBy) = (status, "", null, null);
        (ManagerApprovedAt, ManagerApprovedBy, FinalApprovedAt, FinalApprovedBy) = (null, null, null, null);
    }

    /// <summary>Unlocks an approved entry for a correction. Both approvals must be given again.</summary>
    public void Reopen()
    {
        if (Status is not (RecordStatus.ManagerApproved or RecordStatus.CfoApproved)) throw new InvalidOperationException("Nothing to reopen.");
        Restore(RecordStatus.Pending);
    }

    public Record Copy() => (Record)MemberwiseClone();
}

public class Invoice : TenantEntity, ISoftDelete, IVersioned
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
    /// <summary>The quotation this invoice was made from. Unique in the database, so a quotation gives one invoice only (GAP-013).</summary>
    public Guid? QuoteClaimId { get; set; }
    public decimal ServiceSubtotal { get; set; }
    public decimal GovSubtotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal Vat { get; set; }
    public decimal Total { get; set; }
    /// <summary>Settings version at issue: an old document keeps the business name and wording it was issued with.</summary>
    public int SettingsVersion { get; set; }
    /// <summary>Customer details as they were at issue. Empty on documents from before P03: then the present ones are shown.</summary>
    public string BillToName { get; set; } = "";
    public string BillToTrn { get; set; } = "";
    public string BillToAddress { get; set; } = "";
    /// <summary>Goes up with every edit. 0 = never edited since P03.</summary>
    public int Revision { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    /// <summary>When a quotation was closed without an invoice.</summary>
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>Why the document was cancelled or closed.</summary>
    public string StatusReason { get; set; } = "";
    public DateTimeOffset? DeletedAt { get; set; }
    public uint RowVersion { get; set; }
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
    /// <summary>When the customer's document (visa, licence) expires.</summary>
    public DateOnly? ExpiryDate { get; set; }
    /// <summary>When our work must be finished. Not the same as the expiry and not the day it was finished.</summary>
    public DateOnly? DueDate { get; set; }
    /// <summary>The employee of the customer's company this line is for.</summary>
    public Guid? BeneficiaryId { get; set; }
}

/// <summary>A document as it was before an edit. Written once, never changed.</summary>
public class InvoiceVersion : TenantEntity
{
    public Guid InvoiceId { get; set; }
    /// <summary>The revision this copy shows; 0 = as first issued.</summary>
    public int Revision { get; set; }
    /// <summary>JSON of the document with its lines and totals.</summary>
    public string Snapshot { get; set; } = "{}";
    /// <summary>Why it was replaced.</summary>
    public string Reason { get; set; } = "";
    public Guid? SavedBy { get; set; }
    public string SavedByName { get; set; } = "";
}

/// <summary>
/// One save of bulk entry: what was sent and what happened to every row. It can be archived, never deleted, and archiving does not touch
/// the entries: money is taken back only by rejecting them with a reason.
/// </summary>
public class EntryBatch : TenantEntity, IArchivable
{
    public string No { get; set; } = "";
    /// <summary>File name, or empty for typed rows.</summary>
    public string Name { get; set; } = "";
    /// <summary>typed | file</summary>
    public string Source { get; set; } = "typed";
    /// <summary>The imported file exactly as it was, for downloading.</summary>
    public string Original { get; set; } = "";
    public int Received { get; set; }
    public int Saved { get; set; }
    public Guid? SavedBy { get; set; }
    public string SavedByName { get; set; } = "";
    public DateTimeOffset? ArchivedAt { get; set; }
    public string ArchiveReason { get; set; } = "";
    public List<EntryBatchRow> Rows { get; set; } = [];
}

public class EntryBatchRow
{
    public int Row { get; set; }
    /// <summary>saved | error | repeat</summary>
    public string State { get; set; } = "";
    public string TxnNo { get; set; } = "";
    public string Problem { get; set; } = "";
    public string Date { get; set; } = "";
    public string Customer { get; set; } = "";
    public string Service { get; set; } = "";
    public string ApplicationNo { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal ServiceCharge { get; set; }
    public decimal Discount { get; set; }
    public decimal Commission { get; set; }
    public decimal AgentFee { get; set; }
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
