using ProBookz.Domain.Entities;

namespace ProBookz.Application.Ledger;

/// <summary>
/// Everything the ledger needs for one tenant, loaded once per request (read-only).
/// For very large tenants the heavy reports can later move to SQL views; the formulas stay the same.
/// </summary>
public sealed record LedgerSnapshot
{
    public required TenantSettings Settings { get; init; }
    public List<CashBook> CashBooks { get; init; } = [];
    public List<Customer> Customers { get; init; } = [];
    public List<Agent> Agents { get; init; } = [];
    public List<Staff> Staff { get; init; } = [];
    public List<Owner> Owners { get; init; } = [];
    /// <summary>Not soft-deleted. Rejected rows are included (they are filtered by the ledger).</summary>
    public List<Record> Records { get; init; } = [];
    public List<Invoice> Invoices { get; init; } = [];
    public List<Payment> Payments { get; init; } = [];
    public List<Expense> Expenses { get; init; } = [];
    public List<Adjustment> Adjustments { get; init; } = [];
    public List<ReferralGroup> ReferralGroups { get; init; } = [];
    public List<Leave> Leave { get; init; } = [];
    public List<CardStatement> CardStatements { get; init; } = [];
    public List<LoanDetail> LoanDetails { get; init; } = [];
    public List<ChequeIn> ChequesIn { get; init; } = [];
    public List<ChequeOut> ChequesOut { get; init; } = [];
    public List<OfficeDocument> OfficeDocuments { get; init; } = [];
    public List<Rent> Rents { get; init; } = [];
    public List<Bill> Bills { get; init; } = [];
    public List<VatReturn> VatReturns { get; init; } = [];
    public List<Reminder> Reminders { get; init; } = [];
    public List<Enquiry> Enquiries { get; init; } = [];
    public List<Company> Companies { get; init; } = [];
    public List<CompanyEmployee> CompanyEmployees { get; init; } = [];
    public List<EntityDocument> EntityDocuments { get; init; } = [];
    public List<InvoiceLine> InvoiceLines { get; init; } = [];
}
