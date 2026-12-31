using ProBookz.Domain;
using ProBookz.Domain.Entities;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Application.Ledger;

/// <summary>
/// What one entry does to each account, with one meaning per sign:
/// Customer + owes us more · Book + our own money goes up, − it goes down (for a card or loan: the debt goes up) ·
/// AgentPayable + we owe the agent more · AgentReceivable + the agent owes us more · Vat + output VAT · Profit + earned when the work is finished.
/// FeeNotPaid is the government fee that is charged, but no cash book or card is chosen for it yet.
/// </summary>
public sealed record EntryEffect(decimal Customer, decimal Book, decimal AgentPayable, decimal AgentReceivable, decimal Vat, decimal Profit, decimal FeeNotPaid)
{
    public static readonly EntryEffect None = new(0, 0, 0, 0, 0, 0, 0);
    /// <summary>Always 0: what comes in equals what goes out, plus VAT and profit.</summary>
    public decimal Difference => Customer + Book + AgentReceivable - AgentPayable - Vat - Profit - FeeNotPaid;
}

/// <summary>One entry with its five separate dates and its effect.</summary>
public sealed record EntryTrace(Guid Id, string No, string Service, DateOnly Date, DateOnly Submitted, DateOnly? Completed, DateOnly? ManagerApproved, DateOnly? FinalApproved, DateOnly? Rejected,
    string Status, bool Counted, DateOnly? EarnedOn, EntryEffect Effect, List<string> Problems);
/// <summary>Opening + movements must give the closing balance that the reports show.</summary>
public sealed record AccountCheck(string Account, decimal Opening, decimal Entries, decimal Payments, decimal Expenses, decimal Adjustments, decimal Closing)
{
    public decimal Difference => R2(Opening + Entries + Payments + Expenses + Adjustments - Closing);
}
/// <summary>The same work counted on the date of the entry (as the reports do) or on the day it was finished. Which one is right is PB-Q13.</summary>
public sealed record IncomeCheck(decimal ByEntryDate, decimal ByEntryDateAtCutoff, decimal ByCompletionDate, decimal NotFinishedAtCutoff, decimal Referral, decimal ReferralNotFinished);
/// <summary>Invoice lines that are billed but not finished at the cutoff: paid already (held in advance) or not paid yet.</summary>
public sealed record UnfinishedWork(decimal Billed, decimal PaidInAdvance, decimal NotPaid);
public sealed record StatusTotal(string Status, int Entries, decimal Customer, decimal Profit);
public sealed record LateChange(string No, string What, DateOnly EntryDate, DateOnly ChangedOn);
public sealed record FinanceCheck(DateOnly From, DateOnly To, List<AccountCheck> Accounts, IncomeCheck Income, UnfinishedWork Unfinished, decimal OutputVat, decimal Taxable,
    List<StatusTotal> Statuses, List<LateChange> LateChanges, List<EntryTrace> Entries)
{
    /// <summary>What this answer is. There is no stored copy of an old day and no closed period (GAP-082).</summary>
    public string Basis => "Provisional analytical view, worked out from the entries as they are today. Not a certified account: entries that were changed, rejected or deleted later can give other figures for the same dates.";
}

public sealed partial class Ledger
{
    // ---------- one entry ----------

    /// <summary>The government fee leaves our own money, except when the customer or the agent paid it.</summary>
    public decimal BookEffect(Record r) => r.CashBookId == null || IsCustCard(r) || IsAgentCard(r) ? 0 : -r.Amount;

    /// <summary>The posted effect of an entry. Rejected entries have none.</summary>
    public EntryEffect Effect(Record r)
    {
        if (!Counted(r)) return EntryEffect.None;
        var (payable, receivable) = AgentRowEffect(r);
        return new EntryEffect(CustTotal(r), BookEffect(r), payable, receivable, r.VatAmount, Profit(r), r.CashBookId == null ? r.Amount : 0);
    }

    /// <summary>The day the profit is earned: single entries on their date, invoice lines when the work is finished, else not yet.</summary>
    public static DateOnly? EarnedOn(Record r) => r.InvoiceId == null ? r.Date : r.WorkStatus == WorkStatus.Completed ? r.CompletedOn ?? r.Date : null;

    /// <summary>Effects that no balance shows, because the account is missing on the entry.</summary>
    public List<string> ProblemsOf(Record r)
    {
        var list = new List<string>();
        if (!Counted(r)) return list;
        var e = Effect(r);
        if (r.CustomerId == null && e.Customer != 0) list.Add("No customer: nobody owes the total.");
        if (r.AgentId == null && e.AgentPayable != 0) list.Add("Paid with an agent's card, but no agent is chosen: the debt is in no balance.");
        if (r.AgentId == null && e.AgentReceivable != 0) list.Add("Commission or agent fee without an agent: it is in the profit, but in no balance.");
        if (e.FeeNotPaid != 0) list.Add("No cash book is chosen for the government fee.");
        if (r.VatAmount < 0) list.Add("Negative VAT (rule not decided).");
        return list;
    }

    // ---------- a cutoff day ----------

    /// <summary>Timestamps are business days in the UAE.</summary>
    private static DateOnly? Day(DateTimeOffset? t) => t is { } x ? DateOnly.FromDateTime(x.UtcDateTime.AddHours(4)) : null;

    /// <summary>
    /// The books as they stood at the end of a day: later entries, payments, expenses and adjustments are left out, and work finished or approved later
    /// is open again. A rejection counts for every day, as in all reports. Every balance function works on the result.
    /// </summary>
    public Ledger AsOf(DateOnly cutoff)
    {
        Record then(Record r)
        {
            var open = r.WorkStatus == WorkStatus.Completed && r.CompletedOn > cutoff;
            var notFinal = r.Status == RecordStatus.CfoApproved && Day(r.FinalApprovedAt) > cutoff;
            var notFirst = r.Status is RecordStatus.CfoApproved or RecordStatus.ManagerApproved && Day(r.ManagerApprovedAt) > cutoff;
            if (!open && !notFinal && !notFirst) return r;
            var c = r.Copy();
            if (open) (c.WorkStatus, c.CompletedOn) = (WorkStatus.Pending, null);
            if (notFinal) c.Status = RecordStatus.ManagerApproved;
            if (notFirst) c.Status = RecordStatus.Pending;
            return c;
        }
        return new Ledger(S with
        {
            Records = S.Records.Where(r => r.Date <= cutoff).Select(then).ToList(),
            Invoices = S.Invoices.Where(i => i.Date <= cutoff).ToList(),
            Payments = S.Payments.Where(p => p.Date <= cutoff).ToList(),
            Expenses = S.Expenses.Where(e => e.Date <= cutoff).ToList(),
            Adjustments = S.Adjustments.Where(a => a.Date <= cutoff).ToList(),
        }, cutoff);
    }

    /// <summary>For the finance reviewer: every effect of a period, checked against the balances that the reports show.</summary>
    public FinanceCheck Check(DateOnly from, DateOnly to)
    {
        Ledger start = AsOf(from.AddDays(-1)), end = AsOf(to);
        bool inP(DateOnly d) => d >= from && d <= to;
        var rows = S.Records.Where(r => inP(r.Date)).OrderBy(r => r.Date).ThenBy(r => r.SubmitDate).ToList();
        var pays = S.Payments.Where(p => inP(p.Date)).ToList();
        var costs = S.Expenses.Where(e => inP(e.Date)).ToList();
        var adj = S.Adjustments.Where(a => a.Status == "approved" && inP(a.Date)).ToList();
        decimal to_(string type) => pays.Where(p => p.ToType == type).Sum(p => p.Amount);
        decimal from_(string type) => pays.Where(p => p.FromType == type).Sum(p => p.Amount);
        decimal spent(string type) => costs.Where(e => e.PaidFromType == type).Sum(e => e.Amount);
        AccountCheck line(string name, Func<Ledger, decimal> balance, decimal entries, decimal payments, decimal expenses = 0, decimal adjustments = 0) =>
            new(name, R2(balance(start)), R2(entries), R2(payments), R2(expenses), R2(adjustments), R2(balance(end)));

        var accounts = new List<AccountCheck>
        {
            line("Customers owe us", l => l.S.Customers.Sum(c => l.CustomerBalance(c.Id)), rows.Where(r => r.CustomerId != null).Sum(r => Effect(r).Customer), to_(PartyType.Customer) - from_(PartyType.Customer)),
            line("Our own money (cards and loans are minus)", l => l.S.CashBooks.Sum(c => CbSign(c) * l.CashBookBalance(c.Id)), rows.Sum(r => Effect(r).Book), to_(PartyType.CashBook) - from_(PartyType.CashBook),
                -spent(PartyType.CashBook), adj.Where(a => a.AccountType == PartyType.CashBook).Sum(a => CbSign(_cb.GetValueOrDefault(a.AccountId)) * a.Amount)),
            line("We owe agents", l => l.S.Agents.Sum(a => l.AgentBalanceOf(a.Id).Payable), rows.Where(r => r.AgentId != null).Sum(r => Effect(r).AgentPayable), -to_(PartyType.Agent),
                0, adj.Where(a => a.AccountType == PartyType.Agent).Sum(a => a.Amount)),
            line("Agents owe us", l => l.S.Agents.Sum(a => l.AgentBalanceOf(a.Id).Receivable), rows.Where(r => r.AgentId != null).Sum(r => Effect(r).AgentReceivable), -from_(PartyType.Agent)),
            line("Cash held by staff", l => l.S.Staff.Sum(s => l.StaffBalance(s.Id)), 0, to_(PartyType.Staff) - from_(PartyType.Staff), -spent(PartyType.Staff)),
        };

        var pl = BusinessPl(from, to);
        var income = new IncomeCheck(pl.Profit, end.BusinessPl(from, to).Profit, R2(S.Records.Where(r => Reportable(r) && EarnedOn(r) is { } d && inP(d)).Sum(Profit)),
            R2(end.S.Records.Where(r => inP(r.Date) && end.Reportable(r) && EarnedOn(r) == null).Sum(Profit)), pl.Referral, pl.ReferralNotFinished);
        var vat = VatFor(from, to);
        return new FinanceCheck(from, to, accounts, income, end.Unfinished(), vat.Output, vat.Taxable,
            rows.GroupBy(r => r.Status).OrderBy(g => g.Key).Select(g => new StatusTotal(g.Key, g.Count(), R2(g.Sum(CustTotal)), R2(g.Sum(Profit)))).ToList(),
            Late(to), rows.Select(r => new EntryTrace(r.Id, r.TxnNo, r.Application, r.Date, Day(r.SubmitDate)!.Value, r.CompletedOn, Day(r.ManagerApprovedAt), Day(r.FinalApprovedAt), Day(r.RejectedAt),
                r.Status, Counted(r), Counted(r) ? EarnedOn(r) : null, Effect(r), ProblemsOf(r))).ToList());
    }

    /// <summary>Billed work that is not finished, split by what the customer already paid. An unpaid one is not an advance.</summary>
    public UnfinishedWork Unfinished()
    {
        decimal billed = 0, advance = 0;
        foreach (var customer in Live.Where(r => r.InvoiceId != null && EarnedOn(r) == null && r.CustomerId != null).GroupBy(r => r.CustomerId!.Value))
        {
            var paid = Allocate(customer.Key).Paid;
            foreach (var inv in customer.GroupBy(r => r.InvoiceId!.Value))
            {
                var open = inv.Sum(CustTotal);
                var done = InvoiceRecords(inv.Key).Sum(CustTotal) - open;
                billed += open;
                advance += Math.Clamp(paid.GetValueOrDefault(inv.Key) - done, 0, Math.Max(0, open)); // a payment covers the finished lines first
            }
        }
        return new UnfinishedWork(R2(billed), R2(advance), R2(billed - advance));
    }

    /// <summary>What happened after the cutoff to entries dated before it. These change reports of a closed period.</summary>
    private List<LateChange> Late(DateOnly cutoff)
    {
        var list = new List<LateChange>();
        foreach (var r in S.Records.Where(r => r.Date <= cutoff))
        {
            void add(string what, DateOnly? on) { if (on is { } d && d > cutoff) list.Add(new(r.TxnNo, what, r.Date, d)); }
            add("saved", Day(r.SubmitDate));
            add("work finished", r.WorkStatus == WorkStatus.Completed ? r.CompletedOn : null);
            add("manager approval", Day(r.ManagerApprovedAt));
            add("final approval", Day(r.FinalApprovedAt));
            add("rejected", Day(r.RejectedAt));
        }
        return list.OrderBy(x => x.ChangedOn).ThenBy(x => x.No).ToList();
    }
}
