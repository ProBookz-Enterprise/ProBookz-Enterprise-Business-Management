using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <summary>
/// The customer's hold and credit limit, the same for every way of making the customer owe more. The customer is locked until the transaction ends,
/// so two entries saved at the same moment can't both use the last part of the limit.
/// Above a limit that only warns, the entry is saved and the audit log says so. A block or a hold can be passed only with a role and a reason.
/// </summary>
public sealed class CreditService(AppDbContext db, LedgerLoader loader, ITenantContext tenant)
{
    /// <summary>The reason typed by a person who may pass the block. Each route sets it from its own request.</summary>
    public string? Reason { get; set; }

    /// <summary>Provisional until PB-Q19 is answered: a manager may pass the limit, only the owner or CFO a hold.</summary>
    public static bool MayPass(CreditStatus s, string role) => (s.State == "hold" ? Roles.Approvers : Roles.Managers).Contains(role);

    /// <summary>The books before the change, or null when none of these customers has a hold or a limit. Call it inside a transaction, before saving.</summary>
    public async Task<Ledger?> LockAsync(IEnumerable<Guid> customers)
    {
        var ids = customers.Distinct().ToArray();
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM customers WHERE id = ANY({ids}) ORDER BY id FOR NO KEY UPDATE");
        return await db.Customers.AnyAsync(c => ids.Contains(c.Id) && (c.OnHold || c.CreditLimit != null)) ? await loader.LoadAsync() : null;
    }

    /// <summary>What stops this customer now, or null. A valid reason of a person with the right role lets it pass.</summary>
    public string? Problem(CreditStatus s)
    {
        if (!s.Block) return null;
        if (string.IsNullOrWhiteSpace(Reason)) return s.Message + (s.State == "hold" ? " Saving is blocked." : " Saving is blocked — raise the credit limit or take payment first.");
        if (!MayPass(s, tenant.Role)) return s.Message + (s.State == "hold" ? " Only the owner or CFO can save it with a reason." : " Only a manager, the owner or the CFO can save it with a reason.");
        return Reason.Trim().Length is >= 10 and <= 300 ? null : s.Message + " Enter a reason of at least 10 letters.";
    }

    public void Require(Ledger? books, Guid customer, decimal extra)
    {
        if (books == null || extra < 0) return; // lowers the debt
        var s = books.CreditStatus(customer, extra);
        if (Problem(s) is { } no) throw new BusinessRuleException(no, s.State == "hold" ? "credit_hold" : "credit_block");
        // the message already says how much and which limit; both go to the audit log with the person
        if (s.Block) db.AddAudit("credit_override", nameof(Customer), customer, new { s.State, s.Owes, s.After, s.Limit, reason = Reason!.Trim() });
        else if (s.State == "over" && extra > 0) db.AddAudit("credit_warning", nameof(Customer), customer, new { s.State, s.Owes, s.After, s.Limit });
    }

    /// <summary>What these entries add to the customer's balance. Rejected and deleted ones add nothing.</summary>
    public static decimal Owed(Ledger books, IEnumerable<Record> records, Guid customer) =>
        records.Where(r => r.CustomerId == customer && r.DeletedAt == null).Sum(r => books.Effect(r).Customer);

    /// <summary>For one changed entry: checked only when the customer owes more than before. <paramref name="old"/> is the entry before the change.</summary>
    public async Task CheckChangeAsync(Record old, Record now)
    {
        if (now.CustomerId is not { } customer || await LockAsync([customer]) is not { } books) return;
        var extra = Owed(books, [now], customer) - Owed(books, [old], customer);
        if (extra > 0) Require(books, customer, extra);
    }
}
