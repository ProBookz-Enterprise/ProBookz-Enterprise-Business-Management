namespace ProBookz.Domain;

public abstract class Entity
{
    public Guid Id { get; set; } = Guid.NewGuid();
}

/// <summary>Every business record belongs to one tenant (business). The DbContext filters by TenantId automatically.</summary>
public abstract class TenantEntity : Entity
{
    public Guid TenantId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Money records keep a soft-delete flag so the audit trail stays complete.</summary>
public interface ISoftDelete
{
    DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>
/// The version of the row (PostgreSQL xmin, no extra column). Two people who change the same row at the same time: the second one gets
/// "someone else changed this" instead of overwriting the first (GAP-031).
/// </summary>
public interface IVersioned
{
    uint RowVersion { get; set; }
}

/// <summary>A party or list item that is no longer used. It stays in old records and reports, but new work can't choose it (ReferenceGuard).</summary>
public interface IArchivable
{
    DateTimeOffset? ArchivedAt { get; set; }
    string ArchiveReason { get; set; }
}

public static class RecordStatus
{
    public const string Pending = "pending";
    public const string ManagerApproved = "manager_approved";
    public const string CfoApproved = "cfo_approved";
    public const string Rejected = "rejected";
}

public static class WorkStatus
{
    public const string Pending = "pending";
    public const string Completed = "completed";
}

public static class RecordKind
{
    public const string Entry = "entry";
    public const string InvoiceLine = "invoice_line";
}

public static class InvoiceKind
{
    public const string Invoice = "invoice";
    public const string Quotation = "quotation";
}

public static class InvoiceStatus
{
    public const string Open = "open";
    public const string Draft = "draft";
    public const string Converted = "converted";
    /// <summary>A quotation the customer did not accept. It stays with its number and reason, and can be opened again.</summary>
    public const string Closed = "closed";
    public const string Void = "void";
}

public static class PartyType
{
    public const string Customer = "customer";
    public const string Agent = "agent";
    public const string CashBook = "cashBook";
    public const string Staff = "staff";
    public const string Owner = "owner";
    public static readonly string[] All = [Customer, Agent, CashBook, Staff, Owner];
}

public static class CashBookType
{
    public const string Debit = "debit";
    public const string Credit = "credit";
    public const string Loan = "loan";
    public static bool IsLiability(string t) => t is Credit or Loan;
}

public static class ExpenseType
{
    public const string Expense = "expense";
    public const string OwnerWithdrawal = "owner_withdrawal";
    public const string StaffAdvance = "staff_advance";
    /// <summary>VAT paid to the FTA — not a business cost, so it stays out of P&L.</summary>
    public const string VatPayment = "vat_payment";
}

public static class Roles
{
    public const string Owner = "owner";
    public const string Manager = "manager";
    public const string Cfo = "cfo";
    public const string Accountant = "accountant";
    public const string Staff = "staff";
    public const string Pro = "pro";
    public static readonly string[] All = [Owner, Manager, Cfo, Accountant, Staff, Pro];
    public static readonly string[] Managers = [Owner, Manager, Cfo];
    public static readonly string[] Finance = [Owner, Manager, Cfo, Accountant];
    /// <summary>Everyone in the office except PRO: sales, customers and money screens.</summary>
    public static readonly string[] Office = [Owner, Manager, Cfo, Accountant, Staff];
    /// <summary>Final approval, audit log, backup and partner shares.</summary>
    public static readonly string[] Approvers = [Owner, Cfo];
}

public static class Plans
{
    public const string Basic = "basic";
    public const string Full = "full";

    /// <summary>Modules each plan unlocks. The API refuses module routes that are not in the tenant's plan.</summary>
    public static readonly Dictionary<string, string[]> Modules = new()
    {
        [Basic] = ["core", "sales", "daily", "customers", "money", "reports", "hr", "payroll"],
        [Full] = ["core", "sales", "daily", "customers", "documents", "money", "banking", "reports", "vat", "office", "hr", "payroll", "partners", "hub"],
    };

    public static bool Includes(string plan, string module) => Modules.TryGetValue(plan, out var mods) && mods.Contains(module);
}
