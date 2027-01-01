using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Api.Features;

public static class MoneyEndpoints
{
    public sealed record AdjustmentInput(DateOnly Date, string AccountType, Guid AccountId, decimal Amount, string Category, string Reason, Guid? ReconciliationId);
    public sealed record DecisionInput(string? Note, uint? Version = null);
    public sealed record ReconcileInput(DateOnly Date, string AccountType, Guid AccountId, decimal ActualBalance, string? Note, bool CreateAdjustment);
    public sealed record LoanPayInput(DateOnly Date, Guid FromCashBookId, decimal Amount, decimal? Interest, string? Note);
    public sealed record CardPayInput(DateOnly Date, Guid FromCashBookId, decimal Amount, string? Note);
    public sealed record BankImportInput(Guid CashBookId, string Csv);
    public sealed record BankMatchInput(string? MatchType, Guid? MatchId, string? MatchLabel);
    public sealed record BankBookInput(string Category, decimal VatAmount, string? Note);
    public sealed record MovementRow(DateOnly Date, string Kind, string Ref, string Detail, decimal In, decimal Out, Guid? Id);

    public static void MapMoneyEndpoints(this RouteGroupBuilder t)
    {
        var g = t.MapGroup("").RequireModule("money").RequireRoles(Roles.Office).SaveOnce().WithTags("Money");

        // ---------- payments ----------
        g.MapGet("/payments", async (DateOnly? from, DateOnly? to, string? partyType, Guid? partyId, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var f = from ?? MonthStart(l.Today); var tt = to ?? l.Today;
            return l.S.Payments.Where(p => p.Date >= f && p.Date <= tt
                    && (partyId == null || (p.FromType == partyType && p.FromId == partyId) || (p.ToType == partyType && p.ToId == partyId)))
                .OrderByDescending(p => p.Date).ThenByDescending(p => p.No)
                .Select(p => new { p.Id, p.No, p.Date, p.FromType, p.FromId, from = l.PartyName(p.FromType, p.FromId), p.ToType, p.ToId, to = l.PartyName(p.ToType, p.ToId), p.Amount, p.Note, p.Allocations })
                .ToList();
        });

        g.MapGet("/payments/{id:guid}", async (Guid id, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var p = l.S.Payments.FirstOrDefault(x => x.Id == id);
            return p == null ? Results.NotFound() : Results.Ok(new
            {
                p.Id, p.No, p.Date, p.FromType, p.FromId, from = l.PartyName(p.FromType, p.FromId), p.ToType, p.ToId, to = l.PartyName(p.ToType, p.ToId), p.Amount, p.Note, p.Allocations, p.RowVersion,
            });
        });

        g.MapPost("/payments", async (PaymentInput input, AppDbContext db, MoneyService money) =>
        {
            var p = await money.AddPaymentAsync(input);
            await db.SaveChangesAsync();
            return Results.Ok(p);
        }).RequireRoles(Roles.Office);

        g.MapPut("/payments/{id:guid}", async (Guid id, PaymentInput input, AppDbContext db, MoneyService money) =>
        {
            var p = await db.Payments.Include(x => x.Allocations).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessRuleException("Payment not found.");
            Db.Expect(p, input.Version);
            Db.Require(!await db.ChequesIn.AnyAsync(c => c.PaymentId == id) && !await db.ChequesOut.AnyAsync(c => c.PaymentId == id), "This payment came from a cheque — change the cheque instead.");
            Db.Require(PartyType.All.Contains(input.FromType) && PartyType.All.Contains(input.ToType), "Unknown party type.");
            Db.Require(!(input.FromType == input.ToType && input.FromId == input.ToId), "From and To can't be the same.");
            Db.Require(input.Amount > 0, "Enter an amount.");
            await money.RequirePartyAsync(input.FromType, input.FromId);
            await money.RequirePartyAsync(input.ToType, input.ToId);
            var allocs = (input.Allocations ?? []).Where(a => a.Amount > 0).ToList();
            Db.Require(allocs.Sum(a => a.Amount) <= input.Amount + 0.005m, "You applied more than the payment amount.");
            p.Date = input.Date; p.FromType = input.FromType; p.FromId = input.FromId; p.ToType = input.ToType; p.ToId = input.ToId;
            p.Amount = R2(input.Amount); p.Note = input.Note?.Trim() ?? "";
            db.Entry(p).Property(x => x.Date).IsModified = true; // a new version also when only the applied bills change
            db.PaymentAllocations.RemoveRange(p.Allocations);
            p.Allocations = allocs.Select(a => new PaymentAllocation { PaymentId = p.Id, TargetId = a.TargetId, Amount = R2(a.Amount) }).ToList();
            db.PaymentAllocations.AddRange(p.Allocations); // their ids are set already, so EF would take them for saved rows
            await db.SaveChangesAsync();
            return Results.Ok(p);
        }).RequireRoles(Roles.Finance);

        g.MapDelete("/payments/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            var p = await db.Payments.GetAsync(id, "Payment");
            Db.Require(!await db.ChequesIn.AnyAsync(c => c.PaymentId == id) && !await db.ChequesOut.AnyAsync(c => c.PaymentId == id), "This payment came from a cheque — change the cheque instead.");
            p.DeletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRoles(Roles.Finance);

        // ---------- expenses (incl. partner withdrawals & staff advances) ----------
        g.MapGet("/expenses", async (DateOnly? from, DateOnly? to, string? type, string? category, LedgerLoader loader, ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var f = from ?? MonthStart(l.Today); var tt = to ?? l.Today;
            return l.S.Expenses.Where(e => e.Date >= f && e.Date <= tt && (type == null || e.Type == type) && (category == null || e.Category == category)
                    && (!IsPay(e) || Roles.Finance.Contains(tc.Role))) // salaries and staff advances are pay data (GAP-016)
                .OrderByDescending(e => e.Date)
                .Select(e => new { expense = e, paidFrom = l.PartyName(e.PaidFromType, e.PaidFromId), staff = e.HrStaffId is { } s ? l.PartyName(PartyType.Staff, s) : null })
                .ToList();
        });

        g.MapPost("/expenses", async (Expense e, AppDbContext db, MoneyService money) =>
        {
            e.Id = Guid.NewGuid(); e.TenantId = db.TenantId; e.DeletedAt = null;
            await ValidateExpense(e, money);
            money.AddExpense(e);
            await db.SaveChangesAsync();
            return Results.Ok(e);
        }).RequireRoles(Roles.Office);

        g.MapPut("/expenses/{id:guid}", async (Guid id, Expense body, AppDbContext db, MoneyService money) =>
        {
            var e = await db.Expenses.GetAsync(id, "Expense");
            Db.Require(e.PayrollLineId == null, "This is a salary payment — change it from Payroll.");
            if (body.RowVersion > 0) Db.Expect(e, body.RowVersion);
            Crud.CopyInto(e, body);
            await ValidateExpense(e, money);
            e.Amount = R2(e.Amount); e.VatAmount = R2(e.VatAmount);
            await db.SaveChangesAsync();
            return Results.Ok(e);
        }).RequireRoles(Roles.Finance);

        g.MapDelete("/expenses/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            var e = await db.Expenses.GetAsync(id, "Expense");
            Db.Require(e.PayrollLineId == null, "This is a salary payment — undo it from Payroll.");
            Db.Require(!await db.ChequesOut.AnyAsync(c => c.ExpenseId == id), "This expense came from a cheque — change the cheque instead.");
            e.DeletedAt = DateTimeOffset.UtcNow;
            foreach (var bl in await db.BankLines.Where(b => b.MatchType == "expense" && b.MatchId == id).ToListAsync()) { bl.MatchType = null; bl.MatchId = null; bl.MatchLabel = ""; }
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRoles(Roles.Finance);

        // ---------- cash books ----------
        g.MapGet("/cash-books/summary", async (LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            return l.S.CashBooks.OrderBy(c => c.Name).Select(c => new
            {
                c.Id, c.Name, c.Type, c.IsCustomerCard, c.IsServiceAgentCard, c.CreditLimit,
                balance = l.CashBookBalance(c.Id),
                available = c.Type == CashBookType.Credit ? R2(c.CreditLimit - l.CashBookBalance(c.Id)) : (decimal?)null,
            }).ToList();
        });

        g.MapGet("/cash-books/{id:guid}/statement", async (Guid id, DateOnly? from, DateOnly? to, LedgerLoader loader, ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var cb = l.S.CashBooks.FirstOrDefault(c => c.Id == id);
            if (cb == null) return Results.NotFound();
            var f = from ?? MonthStart(l.Today); var tt = to ?? l.Today;
            var rows = Movements(l, cb).Where(m => m.Date >= f && m.Date <= tt).OrderBy(m => m.Date).ToList();
            // the amount stays, so the balance is right; who was paid is for finance only
            if (!Roles.Finance.Contains(tc.Role))
            {
                var pay = l.S.Expenses.Where(IsPay).Select(e => e.Id).ToHashSet();
                rows = rows.Select(m => m.Id is { } mid && pay.Contains(mid) ? m with { Detail = "Staff payment (details for finance only)", Id = null } : m).ToList();
            }
            var opening = l.CashBookBalance(id, f.AddDays(-1));
            var liability = CashBookType.IsLiability(cb.Type);
            var running = opening;
            var withBal = rows.Select(m =>
            {
                // for a card/loan the balance is "owed": money out increases it
                running = R2(running + (liability ? m.Out - m.In : m.In - m.Out));
                return new { m.Date, m.Kind, m.Ref, m.Detail, m.In, m.Out, m.Id, balance = running };
            }).ToList();
            return Results.Ok(new { cashBook = cb, opening, closing = l.CashBookBalance(id, tt), liability, rows = withBal });
        });

        // ---------- adjustments & reconciliation ----------
        g.MapGet("/adjustments", async (AppDbContext db) => await db.Adjustments.AsNoTracking().OrderByDescending(a => a.Date).ToListAsync()).RequireRoles(Roles.Finance);

        g.MapPost("/adjustments", async (AdjustmentInput a, AppDbContext db, NumberService numbers, MoneyService money) =>
        {
            Db.Require(a.AccountType is PartyType.CashBook or PartyType.Agent, "Adjustments are for cash books or agents.");
            Db.Require(a.Amount != 0, "Enter an amount (+ or −).");
            Db.Require(a.Reason.Trim() != "", "Enter the reason.");
            await money.RequirePartyAsync(a.AccountType, a.AccountId);
            var adj = new Adjustment
            {
                AdjNo = await numbers.NextAsync("ADJ"), Date = a.Date, AccountType = a.AccountType, AccountId = a.AccountId, Amount = R2(a.Amount),
                Category = a.Category, Reason = a.Reason.Trim(), ReconciliationId = a.ReconciliationId,
            };
            db.Adjustments.Add(adj);
            await db.SaveChangesAsync();
            return Results.Ok(adj);
        }).RequireRoles(Roles.Finance);

        g.MapPost("/adjustments/{id:guid}/{decision:regex(^(approve|reject)$)}", async (Guid id, string decision, DecisionInput d, AppDbContext db, ITenantContext tc) =>
        {
            var a = await db.Adjustments.GetAsync(id, "Adjustment");
            Db.Expect(a, Db.Seen(d.Version));
            Db.Require(a.Status == "pending", "Already decided.");
            a.Status = decision == "approve" ? "approved" : "rejected";
            a.DecidedAt = DateTimeOffset.UtcNow; a.DecidedBy = tc.UserId; a.DecisionNote = d.Note ?? "";
            if (a.ReconciliationId is { } rid && await db.Reconciliations.FirstOrDefaultAsync(r => r.Id == rid) is { } rec && a.Status == "approved")
                rec.ResolutionStatus = "resolved";
            await db.SaveChangesAsync();
            return Results.Ok(a);
        }).RequireRoles([Roles.Owner, Roles.Cfo]);

        g.MapGet("/reconciliations", async (AppDbContext db) => await db.Reconciliations.AsNoTracking().OrderByDescending(r => r.Date).ToListAsync()).RequireRoles(Roles.Finance);

        g.MapPost("/reconciliations", async (ReconcileInput r, AppDbContext db, LedgerLoader loader, NumberService numbers) =>
        {
            var l = await loader.LoadAsync();
            var system = r.AccountType == PartyType.CashBook ? l.CashBookBalance(r.AccountId, r.Date) : l.AgentBalanceOf(r.AccountId).Payable;
            var rec = new Reconciliation
            {
                Date = r.Date, AccountType = r.AccountType, AccountId = r.AccountId, SystemBalance = system, ActualBalance = R2(r.ActualBalance),
                Variance = R2(r.ActualBalance - system), Note = r.Note ?? "",
            };
            rec.ResolutionStatus = Math.Abs(rec.Variance) < 0.005m ? "resolved" : "investigating";
            db.Reconciliations.Add(rec);
            if (r.CreateAdjustment && Math.Abs(rec.Variance) >= 0.005m)
            {
                // the adjustment moves the system balance to the actual one; for liabilities the sign is reversed by the ledger
                db.Adjustments.Add(new Adjustment
                {
                    AdjNo = await numbers.NextAsync("ADJ"), Date = r.Date, AccountType = r.AccountType, AccountId = r.AccountId, Amount = rec.Variance,
                    Category = "Reconciliation", Reason = "Reconciliation difference" + (r.Note is { Length: > 0 } ? ": " + r.Note : ""), ReconciliationId = rec.Id,
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(rec);
        }).RequireRoles(Roles.Finance);

        // ---------- cards & loans ----------
        var b = t.MapGroup("").RequireModule("banking").RequireRoles(Roles.Office).SaveOnce().WithTags("Banking");

        b.MapGet("/cards", async (LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            return l.S.CashBooks.Where(c => c.Type == CashBookType.Credit).OrderBy(c => c.Name).Select(l.CardStatus).ToList();
        });

        b.MapPost("/cards/{id:guid}/pay", async (Guid id, CardPayInput p, AppDbContext db, MoneyService money) =>
        {
            var cb = await db.CashBooks.GetAsync(id, "Card");
            Db.Require(cb.Type == CashBookType.Credit, "This is not a credit card.");
            var pay = await money.AddPaymentAsync(new PaymentInput(PartyType.CashBook, p.FromCashBookId, PartyType.CashBook, id, p.Amount, p.Date, p.Note ?? "Card payment", null));
            await db.SaveChangesAsync();
            return Results.Ok(pay);
        }).RequireRoles(Roles.Finance);

        b.MapGet("/loans", async (LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            return l.S.CashBooks.Where(c => c.Type == CashBookType.Loan).OrderBy(c => c.Name).Select(l.LoanView).ToList();
        });

        b.MapGet("/loans/{id:guid}/schedule", async (Guid id, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var cb = l.S.CashBooks.FirstOrDefault(c => c.Id == id && c.Type == CashBookType.Loan);
            if (cb == null) return Results.NotFound();
            var v = l.LoanView(cb);
            return Results.Ok(v.Detail is { Installment: > 0 } d ? Ledger.LoanSchedule(v.Owed, d.InterestRate, d.Installment, v.NextDue) : []);
        });

        b.MapPut("/loans/{id:guid}/details", async (Guid id, LoanDetail body, AppDbContext db) =>
        {
            var cb = await db.CashBooks.GetAsync(id, "Loan");
            Db.Require(cb.Type == CashBookType.Loan, "This cash book is not a loan.");
            Db.Require(body.DueDay is null or (>= 1 and <= 31), "Due day must be 1–31.");
            var d = await db.LoanDetails.FirstOrDefaultAsync(x => x.CashBookId == id);
            if (d == null) { d = new LoanDetail { CashBookId = id }; db.LoanDetails.Add(d); }
            d.Lender = body.Lender; d.LoanAmount = R2(body.LoanAmount); d.StartDate = body.StartDate; d.InterestRate = body.InterestRate;
            d.Installment = R2(body.Installment); d.DueDay = body.DueDay; d.PayFromCashBookId = body.PayFromCashBookId; d.RemindDays = body.RemindDays;
            await db.SaveChangesAsync();
            return Results.Ok(d);
        }).RequireRoles(Roles.Finance);

        // Pays an instalment: interest (reducing balance) is booked as an expense, the rest reduces the loan.
        b.MapPost("/loans/{id:guid}/pay", async (Guid id, LoanPayInput p, AppDbContext db, LedgerLoader loader, MoneyService money) =>
        {
            var l = await loader.LoadAsync();
            var cb = l.S.CashBooks.FirstOrDefault(c => c.Id == id && c.Type == CashBookType.Loan) ?? throw new BusinessRuleException("Loan not found.");
            var owed = l.CashBookBalance(id);
            var rate = l.S.LoanDetails.FirstOrDefault(x => x.CashBookId == id)?.InterestRate ?? 0;
            var amount = R2(p.Amount);
            Db.Require(amount > 0, "Enter an amount.");
            var interest = R2(Math.Min(amount, p.Interest ?? owed * rate / 100 / 12));
            var principal = R2(amount - interest);
            Db.Require(principal <= owed + 0.005m, $"Only {owed:N2} is left on this loan.");
            if (principal > 0)
                await money.AddPaymentAsync(new PaymentInput(PartyType.CashBook, p.FromCashBookId, PartyType.CashBook, id, principal, p.Date, p.Note ?? "Loan instalment", null));
            if (interest > 0)
                money.AddExpense(new Expense
                {
                    Date = p.Date, Category = "Loan interest", Amount = interest, PaidFromType = PartyType.CashBook, PaidFromId = p.FromCashBookId,
                    LoanId = id, Note = "Interest — " + cb.Name,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { principal, interest });
        }).RequireRoles(Roles.Finance);

        // ---------- bank statement import & matching ----------
        b.MapGet("/bank-lines", async (Guid cashBookId, AppDbContext db) =>
            await db.BankLines.AsNoTracking().Where(x => x.CashBookId == cashBookId).OrderByDescending(x => x.Date).ToListAsync()).RequireRoles(Roles.Finance);

        b.MapPost("/bank-lines/import", async (BankImportInput input, AppDbContext db, LedgerLoader loader) =>
        {
            var lines = ParseStatement(input.Csv);
            Db.Require(lines.Count > 0, "No lines found. Use columns: date, description, amount (or date, description, debit, credit).");
            var existing = await db.BankLines.Where(x => x.CashBookId == input.CashBookId).ToListAsync();
            var l = await loader.LoadAsync();
            var cb = l.S.CashBooks.FirstOrDefault(c => c.Id == input.CashBookId) ?? throw new BusinessRuleException("Cash book not found.");
            var candidates = Movements(l, cb).Where(m => m.Id != null).ToList();
            var used = existing.Where(x => x.MatchId != null).Select(x => x.MatchId!.Value).ToHashSet();
            int added = 0, matched = 0, skipped = 0;
            foreach (var (date, desc, amount) in lines)
            {
                if (existing.Any(x => x.Date == date && x.Amount == amount && x.Description == desc)) { skipped++; continue; }
                var bl = new BankLine { CashBookId = input.CashBookId, Date = date, Description = desc, Amount = amount };
                var m = candidates.FirstOrDefault(c => c.Id is { } cid && !used.Contains(cid) && Math.Abs(DaysBetween(c.Date, date)) <= 3
                    && Math.Abs((c.In - c.Out) - amount) < 0.005m);
                if (m != null)
                {
                    bl.MatchType = m.Kind switch { "Payment" => "payment", "Expense" => "expense", _ => "record" };
                    bl.MatchId = m.Id; bl.MatchLabel = $"{m.Kind} {m.Ref} {m.Detail}".Trim();
                    used.Add(m.Id!.Value); matched++;
                }
                db.BankLines.Add(bl); added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, matched, skipped });
        }).RequireRoles(Roles.Finance);

        b.MapPost("/bank-lines/{id:guid}/match", async (Guid id, BankMatchInput m, AppDbContext db) =>
        {
            var bl = await db.BankLines.GetAsync(id, "Bank line");
            bl.MatchType = m.MatchType; bl.MatchId = m.MatchId; bl.MatchLabel = m.MatchType == null ? "" : m.MatchLabel ?? "";
            await db.SaveChangesAsync();
            return Results.Ok(bl);
        }).RequireRoles(Roles.Finance);

        b.MapPost("/bank-lines/{id:guid}/book", async (Guid id, BankBookInput input, AppDbContext db, MoneyService money) =>
        {
            var bl = await db.BankLines.GetAsync(id, "Bank line");
            Db.Require(bl.MatchId == null, "This line is already matched.");
            Db.Require(bl.Amount < 0, "Only money going out can be booked as an expense. Record money in as a payment.");
            var e = money.AddExpense(new Expense
            {
                Date = bl.Date, Category = input.Category, Amount = -bl.Amount, VatAmount = input.VatAmount, PaidFromType = PartyType.CashBook,
                PaidFromId = bl.CashBookId, Note = input.Note ?? bl.Description,
            });
            bl.MatchType = "expense"; bl.MatchId = e.Id; bl.MatchLabel = $"Expense {e.Category}";
            await db.SaveChangesAsync();
            return Results.Ok(bl);
        }).RequireRoles(Roles.Finance);

        b.MapDelete("/bank-lines/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            db.BankLines.Remove(await db.BankLines.GetAsync(id, "Bank line"));
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRoles(Roles.Finance);
    }

    /// <summary>A salary or an advance to a staff member.</summary>
    public static bool IsPay(Expense e) => e.PayrollLineId != null || e.HrStaffId != null;

    private static async Task ValidateExpense(Expense e, MoneyService money)
    {
        Db.Require(e.Type is ExpenseType.Expense or ExpenseType.OwnerWithdrawal or ExpenseType.StaffAdvance, "Unknown expense type.");
        Db.Require(e.Amount > 0, "Enter an amount.");
        await money.RequirePartyAsync(e.PaidFromType, e.PaidFromId);
        if (e.Type == ExpenseType.OwnerWithdrawal) Db.Require(e.OwnerId != null, "Choose the partner.");
        if (e.Type == ExpenseType.StaffAdvance) { Db.Require(e.HrStaffId != null, "Choose the staff member."); e.HrKind = "advance"; e.Category = "Staff advance"; }
    }

    /// <summary>Every movement of one cash book, as money in / money out (from the book's own point of view).</summary>
    public static IEnumerable<MovementRow> Movements(Ledger l, CashBook cb)
    {
        var dummy = cb.IsCustomerCard || cb.IsServiceAgentCard;
        foreach (var r in l.Live.Where(r => r.CashBookId == cb.Id && !dummy))
            yield return new MovementRow(r.Date, "Govt fee", r.TxnNo, $"{r.Application} {(r.CustomerId is { } c ? "· " + l.PartyName(PartyType.Customer, c) : "")}".Trim(), 0, r.Amount, r.Id);
        foreach (var p in l.S.Payments)
        {
            if (p.ToType == PartyType.CashBook && p.ToId == cb.Id) yield return new MovementRow(p.Date, "Payment", p.No, "From " + l.PartyName(p.FromType, p.FromId) + (p.Note != "" ? " · " + p.Note : ""), p.Amount, 0, p.Id);
            if (p.FromType == PartyType.CashBook && p.FromId == cb.Id) yield return new MovementRow(p.Date, "Payment", p.No, "To " + l.PartyName(p.ToType, p.ToId) + (p.Note != "" ? " · " + p.Note : ""), 0, p.Amount, p.Id);
        }
        foreach (var e in l.S.Expenses.Where(e => e.PaidFromType == PartyType.CashBook && e.PaidFromId == cb.Id))
            yield return new MovementRow(e.Date, "Expense", "", e.Category + (e.Note != "" ? " · " + e.Note : ""), 0, e.Amount, e.Id);
        foreach (var a in l.S.Adjustments.Where(a => a.Status == "approved" && a.AccountType == PartyType.CashBook && a.AccountId == cb.Id))
        {
            // an approved adjustment is added to the balance figure (held for cash, owed for card/loan)
            var liability = CashBookType.IsLiability(cb.Type);
            var inc = liability ? a.Amount < 0 : a.Amount > 0;
            yield return new MovementRow(a.Date, "Adjustment", a.AdjNo, a.Reason, inc ? Math.Abs(a.Amount) : 0, inc ? 0 : Math.Abs(a.Amount), null);
        }
    }

    /// <summary>date, description, amount  — or —  date, description, debit, credit. Header row and quoted fields allowed; tab or comma.</summary>
    public static List<(DateOnly Date, string Description, decimal Amount)> ParseStatement(string text)
    {
        var result = new List<(DateOnly, string, decimal)>();
        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy", "dd MMM yyyy", "d MMM yyyy", "dd-MMM-yyyy", "MM/dd/yyyy"];
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            if (raw.Trim() == "") continue;
            var cells = SplitCsv(raw, raw.Contains('\t') ? '\t' : ',');
            while (cells.Count > 0 && cells[^1].Trim() == "") cells.RemoveAt(cells.Count - 1);
            if (cells.Count < 3) continue;
            if (!DateOnly.TryParseExact(cells[0].Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
            static decimal? num(string s)
            {
                s = s.Replace(",", "").Replace("AED", "").Trim();
                if (s == "") return 0;
                var neg = s.StartsWith('(') && s.EndsWith(')');
                return decimal.TryParse(s.Trim('(', ')'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? (neg ? -v : v) : null;
            }
            decimal? amount = cells.Count >= 4 && num(cells[2]) is { } debit && num(cells[3]) is { } credit ? credit - debit : num(cells[2]);
            if (amount is not { } a || a == 0) continue;
            result.Add((date, cells[1].Trim(), R2(a)));
        }
        return result;
    }

    public static List<string> SplitCsv(string line, char sep)
    {
        var cells = new List<string>(); var cur = new System.Text.StringBuilder(); var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else cur.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == sep) { cells.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(ch);
        }
        cells.Add(cur.ToString());
        return cells;
    }
}
