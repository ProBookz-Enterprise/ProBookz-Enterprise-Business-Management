using ProBookz.Domain;
using ProBookz.Domain.Entities;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Application.Ledger;

public sealed record AllocationUnit(Guid Id, string Kind, string Number, DateOnly Date, string Seq, decimal Total);
public sealed record CustomerAllocation(List<AllocationUnit> Units, Dictionary<Guid, decimal> Outstanding, Dictionary<Guid, decimal> Paid, decimal OpeningOutstanding, decimal Deficit, decimal Total, decimal Advance);
public sealed record InvoicePaymentState(decimal Total, decimal Paid, decimal Outstanding);
public sealed record AgentBalance(decimal Payable, decimal Receivable);
public sealed record CreditCheckResult(bool Block, string Message);
/// <summary>State: none (no limit) | ok | near | limit (exactly on it, allowed) | over (warning only) | blocked | hold.</summary>
public sealed record CreditStatus(string State, decimal Owes, decimal After, decimal? Limit, string Message)
{
    public bool Block => State is "blocked" or "hold";
}
public sealed record ReferralEarning(ReferralGroup Group, Record Record, decimal Amount);
public sealed record BusinessPl(List<Record> Records, List<Expense> Expenses, decimal Profit, decimal Referral, decimal ExpenseTotal, decimal Net, decimal ReferralNotFinished);
public sealed record VatPeriod(DateOnly Start, DateOnly End, DateOnly Due, string Label);
public sealed record VatSummary(List<Record> Records, List<Expense> Expenses, decimal Output, decimal Taxable, decimal Input, decimal Net);

/// <summary>
/// Port of the current ProBookz ledger (src/lib/ledger/compute.ts, vat.ts, referral.ts). All balances are derived
/// from records, payments, expenses and approved adjustments — nothing is stored, so balances can never drift.
/// </summary>
public sealed partial class Ledger
{
    public LedgerSnapshot S { get; }
    public DateOnly Today { get; }
    private readonly Dictionary<Guid, CashBook> _cb;
    private readonly Dictionary<Guid, Customer> _cust;
    private readonly Dictionary<Guid, Agent> _agents;

    public Ledger(LedgerSnapshot snapshot, DateOnly today)
    {
        S = snapshot;
        Today = today;
        _cb = snapshot.CashBooks.ToDictionary(c => c.Id);
        _cust = snapshot.Customers.ToDictionary(c => c.Id);
        _agents = snapshot.Agents.ToDictionary(a => a.Id);
    }

    // ---------- records ----------
    public IEnumerable<Record> Live => S.Records.Where(Counted);
    private CashBook? CbOf(Record r) => r.CashBookId is { } id && _cb.TryGetValue(id, out var c) ? c : null;
    public bool IsCustCard(Record r) => CbOf(r)?.IsCustomerCard == true;
    public bool IsAgentCard(Record r) => CbOf(r)?.IsServiceAgentCard == true;
    public static bool Counted(Record r) => r.Status != RecordStatus.Rejected;
    public bool Reportable(Record r) => Counted(r) && (!S.Settings.HideUnapproved || r.Status == RecordStatus.CfoApproved);

    /// <summary>profit = agent commission − customer discount − agent fee + service charge</summary>
    public static decimal Profit(Record r) => r.AgentCommission - r.CusDiscount - r.AgentFee + r.ServiceCharge;

    /// <summary>Invoice lines earn profit only when their work is completed.</summary>
    public static decimal RecognizedProfit(Record r) => r.InvoiceId != null && r.WorkStatus != WorkStatus.Completed ? 0 : Profit(r);

    /// <summary>What the customer owes for the row. The govt fee is excluded when paid with the customer's own card.</summary>
    public decimal CustTotal(Record r) => (IsCustCard(r) ? 0 : r.Amount) - r.CusDiscount + r.ServiceCharge + r.VatAmount;

    // ---------- cash books ----------
    public static int CbSign(CashBook? cb) => cb != null && CashBookType.IsLiability(cb.Type) ? -1 : 1;

    /// <summary>Card opening owed = limit − available at start. Cash/bank/loan: opening balance.</summary>
    public static decimal CbOpeningOwed(CashBook cb) => cb.Type == CashBookType.Credit ? cb.CreditLimit - cb.OpeningBalance : cb.OpeningBalance;

    public decimal ApprovedAdjustments(string type, Guid id, DateOnly? asOf = null) =>
        S.Adjustments.Where(a => a.Status == "approved" && a.AccountType == type && a.AccountId == id && (asOf == null || a.Date <= asOf)).Sum(a => a.Amount);

    /// <summary>Cash/bank: money held. Credit card and loan: amount owed.</summary>
    public decimal CashBookBalance(Guid id, DateOnly? asOf = null)
    {
        if (!_cb.TryGetValue(id, out var cb)) return 0;
        var sign = CbSign(cb);
        bool ok(DateOnly d) => asOf == null || d <= asOf;
        var t = CbOpeningOwed(cb);
        foreach (var r in S.Records) if (r.CashBookId == id && Counted(r) && ok(r.Date)) t += BookEffect(r) * sign;
        foreach (var p in S.Payments)
        {
            if (!ok(p.Date)) continue;
            if (p.FromType == PartyType.CashBook && p.FromId == id) t += -p.Amount * sign;
            if (p.ToType == PartyType.CashBook && p.ToId == id) t += p.Amount * sign;
        }
        foreach (var e in S.Expenses) if (e.PaidFromType == PartyType.CashBook && e.PaidFromId == id && ok(e.Date)) t += -e.Amount * sign;
        return R2(t + ApprovedAdjustments(PartyType.CashBook, id, asOf));
    }

    // ---------- parties ----------
    public string PartyName(string type, Guid id) => type switch
    {
        PartyType.Customer => _cust.TryGetValue(id, out var c) ? c.Name : "?",
        PartyType.Agent => _agents.TryGetValue(id, out var a) ? a.Name : "?",
        PartyType.CashBook => _cb.TryGetValue(id, out var b) ? b.Name : "?",
        PartyType.Staff => S.Staff.FirstOrDefault(s => s.Id == id)?.Name ?? "?",
        PartyType.Owner => S.Owners.FirstOrDefault(o => o.Id == id)?.Name ?? "?",
        _ => "?",
    };

    /// <summary>Money to the party is +, money from the party is −.</summary>
    public decimal TransferNet(string type, Guid id) =>
        S.Payments.Sum(p => (p.ToType == type && p.ToId == id ? p.Amount : 0) - (p.FromType == type && p.FromId == id ? p.Amount : 0));

    // ---------- customers ----------
    public decimal CustomerBalance(Guid id)
    {
        var opening = _cust.TryGetValue(id, out var c) ? c.OpeningBalance : 0;
        return R2(opening + Live.Where(r => r.CustomerId == id).Sum(CustTotal) + TransferNet(PartyType.Customer, id));
    }

    public IEnumerable<Record> InvoiceRecords(Guid invoiceId) => Live.Where(r => r.InvoiceId == invoiceId);

    /// <summary>Oldest-first settlement of a customer's bills (computeCustomerAllocation).</summary>
    public CustomerAllocation Allocate(Guid customerId)
    {
        var opening = _cust.TryGetValue(customerId, out var c) ? c.OpeningBalance : 0;
        var units = new List<AllocationUnit>();
        decimal pool = 0;
        void add(AllocationUnit u)
        {
            if (u.Total > 0.005m) units.Add(u);
            else if (u.Total < -0.005m) pool += -u.Total;
        }
        foreach (var inv in S.Invoices.Where(i => i.Kind == InvoiceKind.Invoice && i.CustomerId == customerId && i.Status != InvoiceStatus.Void))
        {
            var recs = InvoiceRecords(inv.Id).ToList();
            if (recs.Count == 0) continue;
            add(new AllocationUnit(inv.Id, "invoice", inv.No, inv.Date, inv.CreatedAt.ToString("O"), recs.Sum(CustTotal)));
        }
        foreach (var r in Live.Where(r => r.CustomerId == customerId && r.InvoiceId == null))
            add(new AllocationUnit(r.Id, "entry", r.TxnNo, r.Date, r.SubmitDate.ToString("O"), CustTotal(r)));
        units.Sort((a, b) => a.Date != b.Date ? a.Date.CompareTo(b.Date) : string.CompareOrdinal(a.Seq, b.Seq));

        var explicitPaid = new Dictionary<Guid, decimal>();
        foreach (var p in S.Payments)
        {
            if (p.ToType == PartyType.Customer && p.ToId == customerId) pool -= p.Amount;
            if (!(p.FromType == PartyType.Customer && p.FromId == customerId)) continue;
            decimal alloc = 0;
            foreach (var a in p.Allocations)
            {
                explicitPaid[a.TargetId] = explicitPaid.GetValueOrDefault(a.TargetId) + a.Amount;
                alloc += a.Amount;
            }
            pool += p.Amount - alloc;
        }
        var ids = units.Select(u => u.Id).ToHashSet();
        foreach (var k in explicitPaid.Keys.ToList())
            if (!ids.Contains(k)) { pool += explicitPaid[k]; explicitPaid.Remove(k); }

        var openOut = Math.Max(0, opening);
        if (opening < 0) pool += -opening;
        decimal deficit = 0;
        if (pool < 0) { deficit = -pool; pool = 0; }
        var op = Math.Min(openOut, pool); pool -= op; openOut -= op;

        var outstanding = new Dictionary<Guid, decimal>();
        var paid = new Dictionary<Guid, decimal>();
        foreach (var u in units)
        {
            var left = u.Total - explicitPaid.GetValueOrDefault(u.Id);
            if (left < 0) { pool += -left; left = 0; }
            var take = Math.Min(left, pool); pool -= take; left -= take;
            outstanding[u.Id] = R2(left);
            paid[u.Id] = R2(u.Total - left);
        }
        return new CustomerAllocation(units, outstanding, paid, R2(openOut), R2(deficit), R2(openOut + deficit + outstanding.Values.Sum()), R2(pool));
    }

    public InvoicePaymentState? InvoiceState(Invoice inv)
    {
        if (inv.Kind != InvoiceKind.Invoice) return null;
        var total = R2(InvoiceRecords(inv.Id).Sum(CustTotal));
        decimal paid = inv.CustomerId is { } cid
            ? Allocate(cid).Paid.GetValueOrDefault(inv.Id)
            : R2(S.Payments.SelectMany(p => p.Allocations).Where(a => a.TargetId == inv.Id).Sum(a => a.Amount));
        return new InvoicePaymentState(total, paid, R2(total - paid));
    }

    public CreditCheckResult? CreditCheck(Guid customerId, decimal extra)
    {
        if (!_cust.TryGetValue(customerId, out var c)) return null;
        if (c.OnHold) return new(true, $"{c.Name} is on hold{(c.HoldReason != "" ? ": " + c.HoldReason : "")}.");
        if (c.CreditLimit is not { } limit) return null;
        var after = R2(CustomerBalance(customerId) + extra);
        return after > limit + 0.005m ? new CreditCheckResult(c.CreditMode == "block", $"{c.Name} will owe {after:N2}, over the credit limit of {limit:N2}.") : null;
    }

    /// <summary>The same check with every state, for the screens and the audit log. It blocks exactly when <see cref="CreditCheck"/> blocks.</summary>
    public CreditStatus CreditStatus(Guid customerId, decimal extra)
    {
        var owes = CustomerBalance(customerId);
        var after = R2(owes + extra);
        if (!_cust.TryGetValue(customerId, out var c)) return new("none", owes, after, null, "");
        if (CreditCheck(customerId, extra) is { } no) return new(c.OnHold ? "hold" : no.Block ? "blocked" : "over", owes, after, c.CreditLimit, no.Message);
        if (c.CreditLimit is not { } limit) return new("none", owes, after, null, "");
        if (limit > 0 && Math.Abs(after - limit) <= 0.005m) return new("limit", owes, after, limit, $"{c.Name} will owe {after:N2}, exactly the credit limit.");
        return limit > 0 && after >= limit * S.Settings.CreditWarnPercent / 100 ? new("near", owes, after, limit, $"{c.Name} will owe {after:N2} of the credit limit of {limit:N2}.") : new("ok", owes, after, limit, "");
    }

    // ---------- agents ----------
    /// <summary>The three cases: own cash book; agent card + deferred; agent card + deducted.</summary>
    public (decimal Payable, decimal Receivable) AgentRowEffect(Record r)
    {
        if (!IsAgentCard(r)) return (0, r.AgentCommission - r.AgentFee);
        var settlement = r.AgentSettlement ?? (r.AgentId is { } aid && _agents.TryGetValue(aid, out var a) ? a.CommissionSettlement : "deducted");
        // Agent fee on agent's-card work is owed to the agent too (probookz.net migration 042).
        return settlement == "deferred" ? (r.Amount + r.AgentFee, r.AgentCommission) : (r.Amount - r.AgentCommission + r.AgentFee, 0);
    }

    public AgentBalance AgentBalanceOf(Guid id)
    {
        _agents.TryGetValue(id, out var a);
        var recs = Live.Where(r => r.AgentId == id).Select(AgentRowEffect).ToList();
        var paidTo = S.Payments.Where(p => p.ToType == PartyType.Agent && p.ToId == id).Sum(p => p.Amount);
        var paidFrom = S.Payments.Where(p => p.FromType == PartyType.Agent && p.FromId == id).Sum(p => p.Amount);
        return new AgentBalance(
            R2((a?.OpeningPayable ?? 0) + recs.Sum(x => x.Payable) - paidTo + ApprovedAdjustments(PartyType.Agent, id)),
            R2((a?.OpeningReceivable ?? 0) + recs.Sum(x => x.Receivable) - paidFrom));
    }

    /// <summary>Cash a staff member holds for the business.</summary>
    public decimal StaffBalance(Guid id)
    {
        var s = S.Staff.FirstOrDefault(x => x.Id == id);
        return R2((s?.OpeningBalance ?? 0) + TransferNet(PartyType.Staff, id)
                  - S.Expenses.Where(e => e.PaidFromType == PartyType.Staff && e.PaidFromId == id).Sum(e => e.Amount));
    }

    // ---------- P&L, referral, VAT ----------
    /// <summary>Salary expenses count gross of the advance recovered; VAT is not a cost.</summary>
    public static decimal PlAmount(Expense e) => e.Amount + e.AdvanceRecovered - e.VatAmount;
    public static bool IsReferralPayout(Expense e) => e.CommissionGroupId != null;

    public static decimal CommissionOf(ReferralGroup g, Record r) =>
        g.Type == "percent" ? Math.Round(Math.Max(0, RecognizedProfit(r)) * g.Percent) / 100 : g.PerEntry;

    public bool CountsFor(ReferralGroup g, Record r) =>
        r.CustomerId is { } cid && g.CustomerIds.Contains(cid) && (g.From == null || r.Date >= g.From) && Reportable(r);

    public List<ReferralEarning> ReferralEarnings(IEnumerable<Record> records, IEnumerable<ReferralGroup>? groups = null)
    {
        var list = records.ToList();
        var outList = new List<ReferralEarning>();
        foreach (var g in groups ?? S.ReferralGroups)
            foreach (var r in list)
                if (CountsFor(g, r)) outList.Add(new ReferralEarning(g, r, CommissionOf(g, r)));
        return outList;
    }

    public BusinessPl BusinessPl(DateOnly? from, DateOnly? to)
    {
        bool inR(DateOnly d) => (from == null || d >= from) && (to == null || d <= to);
        var recs = S.Records.Where(r => inR(r.Date) && Reportable(r)).ToList();
        var exp = S.Expenses.Where(e => e.Type == ExpenseType.Expense && !IsReferralPayout(e) && inR(e.Date)).ToList();
        var profit = recs.Sum(RecognizedProfit);
        var earned = ReferralEarnings(recs);
        var referral = earned.Sum(x => x.Amount);
        // P7 (PB-D05): a fixed commission counts from the day of the entry, even while the work is open. Shown apart until the owner decides.
        var notFinished = earned.Where(x => EarnedOn(x.Record) == null).Sum(x => x.Amount);
        var expenses = exp.Sum(PlAmount);
        return new BusinessPl(recs, exp, R2(profit), R2(referral), R2(expenses), R2(profit - referral - expenses), R2(notFinished));
    }

    public static VatPeriod VatPeriodOf(DateOnly date, int endMonth)
    {
        var ends = new[] { endMonth, endMonth + 3, endMonth + 6, endMonth + 9 }.Select(x => (x - 1) % 12 + 1).ToHashSet();
        var k = 0;
        while (!ends.Contains((date.Month + k - 1) % 12 + 1)) k++;
        var endM = (date.Month + k - 1) % 12 + 1;
        var endY = date.Year + (date.Month + k - 1) / 12;
        var end = MonthEnd(new DateOnly(endY, endM, 1));
        var start = new DateOnly(endY, endM, 1).AddMonths(-2);
        var due = new DateOnly(endY, endM, 1).AddMonths(1).AddDays(27);
        return new VatPeriod(start, end, due, $"{start:MMM}–{end:MMMM yyyy}");
    }

    public VatSummary VatFor(DateOnly from, DateOnly to)
    {
        var recs = S.Records.Where(r => r.Date >= from && r.Date <= to && Reportable(r)).ToList();
        var exp = S.Expenses.Where(e => e.Date >= from && e.Date <= to && e.VatAmount > 0).ToList();
        var output = R2(recs.Sum(r => r.VatAmount));
        var taxable = R2(recs.Where(r => r.VatAmount > 0).Sum(r => r.ServiceCharge - r.CusDiscount));
        var input = S.Settings.ClaimInputVat ? R2(exp.Sum(e => e.VatAmount)) : 0;
        return new VatSummary(recs, exp, output, taxable, input, R2(output - input));
    }
}
