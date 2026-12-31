using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Api.Features;

public sealed record AllocationInput(Guid TargetId, decimal Amount);
public sealed record PaymentInput(string FromType, Guid FromId, string ToType, Guid ToId, decimal Amount, DateOnly Date, string? Note, List<AllocationInput>? Allocations, uint? Version = null);

public sealed class MoneyService(AppDbContext db, NumberService numbers)
{
    /// <summary>Adds a payment to the context (caller saves). Validates parties and allocations.</summary>
    public async Task<Payment> AddPaymentAsync(PaymentInput p)
    {
        Db.Require(PartyType.All.Contains(p.FromType) && PartyType.All.Contains(p.ToType), "Unknown party type.");
        Db.Require(!(p.FromType == p.ToType && p.FromId == p.ToId), "From and To can't be the same.");
        var amount = R2(p.Amount);
        Db.Require(amount > 0, "Enter an amount.");
        await RequirePartyAsync(p.FromType, p.FromId);
        await RequirePartyAsync(p.ToType, p.ToId);
        var allocs = (p.Allocations ?? []).Where(a => a.Amount > 0).ToList();
        Db.Require(allocs.Sum(a => a.Amount) <= amount + 0.005m, "You applied more than the payment amount.");
        Db.Require(allocs.Count == 0 || p.FromType == PartyType.Customer, "Only customer payments can be applied to bills.");
        var pay = new Payment
        {
            No = await numbers.NextAsync("PAY"), Date = p.Date, FromType = p.FromType, FromId = p.FromId, ToType = p.ToType, ToId = p.ToId,
            Amount = amount, Note = p.Note?.Trim() ?? "",
        };
        pay.Allocations = allocs.Select(a => new PaymentAllocation { PaymentId = pay.Id, TargetId = a.TargetId, Amount = R2(a.Amount) }).ToList();
        db.Payments.Add(pay);
        return pay;
    }

    public async Task RequirePartyAsync(string type, Guid id)
    {
        var exists = type switch
        {
            PartyType.Customer => await db.Customers.AnyAsync(x => x.Id == id),
            PartyType.Agent => await db.Agents.AnyAsync(x => x.Id == id),
            PartyType.CashBook => await db.CashBooks.AnyAsync(x => x.Id == id),
            PartyType.Staff => await db.Staff.AnyAsync(x => x.Id == id),
            PartyType.Owner => await db.Owners.AnyAsync(x => x.Id == id),
            _ => false,
        };
        Db.Require(exists, $"The selected {type} was not found.");
    }

    public Expense AddExpense(Expense e)
    {
        Db.Require(e.Amount > 0, "Enter an amount.");
        Db.Require(e.VatAmount >= 0 && e.VatAmount <= e.Amount, "VAT can't be more than the amount.");
        e.Amount = R2(e.Amount); e.VatAmount = R2(e.VatAmount);
        db.Expenses.Add(e);
        return e;
    }
}
