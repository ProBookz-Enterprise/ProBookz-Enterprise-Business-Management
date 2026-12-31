using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Api.Features;

public static class OfficeEndpoints
{
    public sealed record RenewInput(DateOnly RenewedOn, DateOnly NewExpiry, decimal Cost, Guid? PaidFrom);
    public sealed record BillPayInput(DateOnly Date, decimal Amount, Guid PaidFrom, decimal VatAmount, string? Note);
    public sealed record RentChequesInput(Guid CashBookId, string FirstChequeNo, DateOnly FirstDate);
    public sealed record RentRenewInput(DateOnly NewStart, DateOnly NewEnd, decimal AnnualRent);
    public sealed record DepositInput(DateOnly Date, Guid CashBookId);
    public sealed record ClearInput(DateOnly Date);
    public sealed record BounceInput(DateOnly Date, string? Reason);

    public static void MapOfficeEndpoints(this RouteGroupBuilder t)
    {
        var g = t.MapGroup("/office").RequireModule("office").RequireRoles(Roles.Office).SaveOnce().WithTags("Office");

        // ---------- office documents ----------
        g.MapGet("/renewals", async (AppDbContext db) => await db.Renewals.AsNoTracking().OrderByDescending(r => r.RenewedOn).ToListAsync());

        g.MapPost("/documents/{id:guid}/renew", async (Guid id, RenewInput r, AppDbContext db, MoneyService money) =>
        {
            var d = await db.OfficeDocuments.GetAsync(id, "Document");
            Db.Require(d.ExpiryDate == null || r.NewExpiry > d.ExpiryDate, "The new expiry must be after the current one.");
            var ren = new Renewal { DocumentId = id, RenewedOn = r.RenewedOn, OldExpiry = d.ExpiryDate, NewExpiry = r.NewExpiry, Cost = R2(r.Cost) };
            if (r.Cost > 0)
            {
                Db.Require(r.PaidFrom != null, "Choose where the renewal cost was paid from.");
                ren.ExpenseId = money.AddExpense(Db.NewExpense(r.RenewedOn, "Licence & fees", r.Cost, r.PaidFrom!.Value, $"Renewal — {d.DocType} {d.Number}")).Id;
            }
            d.ExpiryDate = r.NewExpiry;
            db.Renewals.Add(ren);
            await db.SaveChangesAsync();
            return Results.Ok(ren);
        }).RequireRoles(Roles.Finance);

        // ---------- bills ----------
        g.MapPost("/bills/{id:guid}/pay", async (Guid id, BillPayInput p, AppDbContext db, MoneyService money) =>
        {
            var b = await db.Bills.GetAsync(id, "Bill");
            var e = Db.NewExpense(p.Date, b.Category, p.Amount, p.PaidFrom, p.Note ?? $"{b.Name} {b.Provider} {b.AccountNo}".Trim());
            e.VatAmount = p.VatAmount; e.BillId = b.Id;
            money.AddExpense(e);
            b.NextDue = b.Frequency switch
            {
                "quarterly" => b.NextDue.AddMonths(3),
                "half_yearly" => b.NextDue.AddMonths(6),
                "yearly" => b.NextDue.AddYears(1),
                _ => b.NextDue.AddMonths(1),
            };
            await db.SaveChangesAsync();
            return Results.Ok(b);
        }).RequireRoles(Roles.Finance);

        // ---------- rent ----------
        g.MapPost("/rents/{id:guid}/cheques", async (Guid id, RentChequesInput r, AppDbContext db) =>
        {
            var rent = await db.Rents.GetAsync(id, "Rent");
            Db.Require(rent.ChequesCount is > 0 and <= 12, "Set the number of cheques (1–12).");
            Db.Require(!await db.ChequesOut.AnyAsync(c => c.RentId == id && c.ChequeDate >= rent.StartDate && c.Status != "cancelled"), "Cheques for this contract were already created.");
            var each = R2(rent.AnnualRent / rent.ChequesCount);
            var step = 12 / rent.ChequesCount;
            long.TryParse(r.FirstChequeNo, out var no);
            var list = new List<ChequeOut>();
            for (var i = 0; i < rent.ChequesCount; i++)
            {
                var amt = i == rent.ChequesCount - 1 ? R2(rent.AnnualRent - each * (rent.ChequesCount - 1)) : each;
                list.Add(new ChequeOut
                {
                    CashBookId = r.CashBookId, ChequeNo = no > 0 ? (no + i).ToString().PadLeft(r.FirstChequeNo.Length, '0') : r.FirstChequeNo, Payee = rent.Landlord,
                    Amount = amt, ChequeDate = r.FirstDate.AddMonths(i * step), Purpose = "Rent", RentId = id, Note = $"Rent {i + 1}/{rent.ChequesCount} — {rent.Property}",
                });
            }
            db.ChequesOut.AddRange(list);
            await db.SaveChangesAsync();
            return Results.Ok(list);
        }).RequireRoles(Roles.Finance);

        g.MapPost("/rents/{id:guid}/renew", async (Guid id, RentRenewInput r, AppDbContext db) =>
        {
            var old = await db.Rents.GetAsync(id, "Rent");
            Db.Require(r.NewEnd > r.NewStart, "The end date must be after the start date.");
            old.Archived = true;
            var renewed = new Rent
            {
                Property = old.Property, Landlord = old.Landlord, EjariNo = old.EjariNo, AnnualRent = R2(r.AnnualRent), StartDate = r.NewStart, EndDate = r.NewEnd,
                ChequesCount = old.ChequesCount, SecurityDeposit = old.SecurityDeposit, RemindDays = old.RemindDays, Note = old.Note,
                IncreasePercent = old.AnnualRent > 0 ? R2((r.AnnualRent - old.AnnualRent) * 100 / old.AnnualRent) : 0,
            };
            db.Rents.Add(renewed);
            await db.SaveChangesAsync();
            return Results.Ok(renewed);
        }).RequireRoles(Roles.Finance);

        // ---------- cheques received ----------
        g.MapPost("/cheques-in/{id:guid}/deposit", async (Guid id, DepositInput d, AppDbContext db) =>
        {
            var c = await db.ChequesIn.GetAsync(id, "Cheque");
            Db.Require(c.Status is "in_hand" or "bounced", "Only cheques in hand (or bounced, to re-present) can be deposited.");
            var cb = await db.CashBooks.GetAsync(d.CashBookId, "Bank");
            Db.Require(cb.Type == CashBookType.Debit, "Deposit into a bank account.");
            c.Status = "deposited"; c.DepositedOn = d.Date; c.DepositCashBookId = d.CashBookId; c.BounceReason = "";
            await db.SaveChangesAsync();
            return Results.Ok(c);
        }).RequireRoles(Roles.Finance);

        g.MapPost("/cheques-in/{id:guid}/clear", async (Guid id, ClearInput d, AppDbContext db, MoneyService money) =>
        {
            var c = await db.ChequesIn.GetAsync(id, "Cheque");
            Db.Require(c.Status == "deposited" && c.DepositCashBookId != null, "Deposit the cheque first.");
            var p = await money.AddPaymentAsync(new PaymentInput(PartyType.Customer, c.CustomerId, PartyType.CashBook, c.DepositCashBookId!.Value, c.Amount, d.Date,
                $"Cheque {c.ChequeNo} {c.Bank}".Trim() + (c.ForInvoices != "" ? " · for " + c.ForInvoices : ""), null));
            c.Status = "cleared"; c.ClearedOn = d.Date; c.PaymentId = p.Id;
            await db.SaveChangesAsync();
            return Results.Ok(c);
        }).RequireRoles(Roles.Finance);

        g.MapPost("/cheques-in/{id:guid}/bounce", async (Guid id, BounceInput b, AppDbContext db) =>
        {
            var c = await db.ChequesIn.GetAsync(id, "Cheque");
            Db.Require(c.Status is "deposited" or "cleared", "Only deposited or cleared cheques can bounce.");
            if (c.PaymentId is { } pid && await db.Payments.FirstOrDefaultAsync(p => p.Id == pid) is { } pay) pay.DeletedAt = DateTimeOffset.UtcNow;
            c.Status = "bounced"; c.PaymentId = null; c.ClearedOn = null; c.BounceReason = b.Reason ?? "";
            await db.SaveChangesAsync();
            return Results.Ok(c);
        }).RequireRoles(Roles.Finance);

        g.MapPost("/cheques-in/{id:guid}/{action:regex(^(return|cancel)$)}", async (Guid id, string action, AppDbContext db) =>
        {
            var c = await db.ChequesIn.GetAsync(id, "Cheque");
            Db.Require(c.Status is "in_hand" or "bounced", "Only cheques in hand or bounced can be returned or cancelled.");
            c.Status = action == "return" ? "returned" : "cancelled";
            await db.SaveChangesAsync();
            return Results.Ok(c);
        }).RequireRoles(Roles.Finance);

        // ---------- cheques issued ----------
        g.MapPost("/cheques-out/{id:guid}/clear", async (Guid id, ClearInput d, AppDbContext db, MoneyService money) =>
        {
            var c = await db.ChequesOut.GetAsync(id, "Cheque");
            Db.Require(c.Status is "issued" or "bounced", "Only issued cheques can be cleared.");
            var category = c.Purpose switch { "Rent" => "Rent", "Salary" => "Salaries", "Utilities" => "Utilities", _ => "Other" };
            var e = money.AddExpense(Db.NewExpense(d.Date, category, c.Amount, c.CashBookId, $"Cheque {c.ChequeNo} to {c.Payee}" + (c.Note != "" ? " · " + c.Note : "")));
            c.Status = "cleared"; c.ClearedOn = d.Date; c.ExpenseId = e.Id;
            await db.SaveChangesAsync();
            return Results.Ok(c);
        }).RequireRoles(Roles.Finance);

        g.MapPost("/cheques-out/{id:guid}/{action:regex(^(bounce|cancel)$)}", async (Guid id, string action, AppDbContext db) =>
        {
            var c = await db.ChequesOut.GetAsync(id, "Cheque");
            Db.Require(action == "bounce" ? c.Status is "issued" or "cleared" : c.Status == "issued", action == "bounce" ? "Only issued or cleared cheques can bounce." : "Only issued cheques can be cancelled.");
            if (c.ExpenseId is { } eid && await db.Expenses.FirstOrDefaultAsync(e => e.Id == eid) is { } exp) exp.DeletedAt = DateTimeOffset.UtcNow;
            if (c.PaymentId is { } pid && await db.Payments.FirstOrDefaultAsync(p => p.Id == pid) is { } pay) pay.DeletedAt = DateTimeOffset.UtcNow;
            c.Status = action == "bounce" ? "bounced" : "cancelled"; c.ExpenseId = null; c.PaymentId = null; c.ClearedOn = null;
            await db.SaveChangesAsync();
            return Results.Ok(c);
        }).RequireRoles(Roles.Finance);

        // ---------- one-screen overview ----------
        g.MapGet("/overview", async (LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var today = l.Today; var soon = today.AddDays(30);
            return new
            {
                documents = l.S.OfficeDocuments.Where(d => !d.Archived && d.ExpiryDate <= today.AddDays(d.RemindDays)).OrderBy(d => d.ExpiryDate),
                bills = l.S.Bills.Where(b => !b.Archived && b.NextDue <= today.AddDays(b.RemindDays)).OrderBy(b => b.NextDue),
                rents = l.S.Rents.Where(r => !r.Archived && r.EndDate <= today.AddDays(r.RemindDays)).OrderBy(r => r.EndDate),
                chequesIn = l.S.ChequesIn.Where(c => c.Status == "in_hand" && c.ChequeDate <= soon).OrderBy(c => c.ChequeDate)
                    .Select(c => new { cheque = c, customer = l.PartyName(PartyType.Customer, c.CustomerId) }),
                chequesOut = l.S.ChequesOut.Where(c => c.Status == "issued" && c.ChequeDate <= soon).OrderBy(c => c.ChequeDate)
                    .Select(c => new { cheque = c, from = l.PartyName(PartyType.CashBook, c.CashBookId), balance = l.CashBookBalance(c.CashBookId) }),
            };
        });
    }
}
