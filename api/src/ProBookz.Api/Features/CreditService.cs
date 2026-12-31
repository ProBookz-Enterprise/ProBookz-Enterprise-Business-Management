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
/// </summary>
public sealed class CreditService(AppDbContext db, LedgerLoader loader)
{
    /// <summary>The books before the change, or null when none of these customers has a hold or a limit. Call it inside a transaction, before saving.</summary>
    public async Task<Ledger?> LockAsync(IEnumerable<Guid> customers)
    {
        var ids = customers.Distinct().ToArray();
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM customers WHERE id = ANY({ids}) ORDER BY id FOR NO KEY UPDATE");
        return await db.Customers.AnyAsync(c => ids.Contains(c.Id) && (c.OnHold || c.CreditLimit != null)) ? await loader.LoadAsync() : null;
    }

    public static void Require(Ledger? books, Guid customer, decimal extra)
    {
        if (extra < 0) return; // lowers the debt
        if (books?.CreditCheck(customer, extra) is { Block: true } check)
            throw new BusinessRuleException(check.Message + " Saving is blocked — raise the credit limit or take payment first.");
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
