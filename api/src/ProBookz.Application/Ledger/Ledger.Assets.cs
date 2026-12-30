using ProBookz.Domain;
using ProBookz.Domain.Entities;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Application.Ledger;

public sealed record LoanHistoryRow(DateOnly Date, string Kind, decimal Amount, string Note, string Other);
public sealed record LoanViewModel(CashBook CashBook, LoanDetail? Detail, decimal Owed, decimal Repaid, decimal Received, decimal InterestPaid, bool PaidThisMonth, DateOnly? NextDue, int? DaysToDue, string Status, int? Remaining, List<LoanHistoryRow> History);
public sealed record LoanScheduleRow(DateOnly Date, decimal Payment, decimal Interest, decimal Principal, decimal Balance);
public sealed record CardStatusModel(CashBook CashBook, decimal Owed, decimal Limit, decimal Available, decimal UsedPercent, CardStatement? Statement, string State, decimal Due, DateOnly? DueDate, bool Alert);
/// <summary>A dashboard alert. <paramref name="Module"/> and <paramref name="Roles"/> say who may see it; the link always opens an existing screen.</summary>
public sealed record Alert(string Level, string Text, string Link, string Module, string[] Roles)
{
    public bool VisibleTo(string role, string plan) => Roles.Contains(role) && Plans.Includes(plan, Module);
}
public sealed record ExpiryItem(string Group, string Owner, string Link, string Document, string Number, DateOnly? Expiry, string Phone, int? Days);

public sealed partial class Ledger
{
    // ---------- loans (loans.ts) ----------
    public LoanViewModel LoanView(CashBook cb)
    {
        var d = S.LoanDetails.FirstOrDefault(x => x.CashBookId == cb.Id);
        var owed = CashBookBalance(cb.Id);
        var ins = S.Payments.Where(p => p.ToType == PartyType.CashBook && p.ToId == cb.Id).ToList();
        var outs = S.Payments.Where(p => p.FromType == PartyType.CashBook && p.FromId == cb.Id).ToList();
        var interest = S.Expenses.Where(e => e.Category == "Loan interest" && e.LoanId == cb.Id).ToList();
        var history = ins.Select(p => new LoanHistoryRow(p.Date, "Repaid", p.Amount, p.Note, PartyName(p.FromType, p.FromId)))
            .Concat(outs.Select(p => new LoanHistoryRow(p.Date, "Received", p.Amount, p.Note, PartyName(p.ToType, p.ToId))))
            .Concat(interest.Select(e => new LoanHistoryRow(e.Date, "Interest", e.Amount, e.Note, PartyName(e.PaidFromType, e.PaidFromId))))
            .OrderByDescending(h => h.Date).ToList();
        var paidThisMonth = ins.Any(p => p.Date.Year == Today.Year && p.Date.Month == Today.Month);
        DateOnly? nextDue = null; int? dtd = null;
        var status = owed <= 0.005m ? "closed" : "no-schedule";
        if (d?.DueDay is { } day && day > 0 && owed > 0.005m)
        {
            var thisDue = DueDateIn(Today.Year, Today.Month - 1, day);
            nextDue = paidThisMonth ? DueDateIn(Today.Year, Today.Month, day) : thisDue;
            dtd = DaysBetween(Today, nextDue.Value);
            status = dtd < 0 ? "overdue" : dtd <= (d.RemindDays > 0 ? d.RemindDays : 5) ? "due" : "ok";
        }
        int? remaining = d is { Installment: > 0 } && owed > 0 ? (int)Math.Ceiling(owed / d.Installment - 0.000000001m) : null;
        return new LoanViewModel(cb, d, owed, ins.Sum(p => p.Amount), outs.Sum(p => p.Amount), interest.Sum(e => e.Amount), paidThisMonth, nextDue, dtd, status, remaining, history);
    }

    /// <summary>Reducing-balance repayment plan.</summary>
    public static List<LoanScheduleRow> LoanSchedule(decimal owed, decimal ratePct, decimal installment, DateOnly? firstDue, int max = 120)
    {
        var rows = new List<LoanScheduleRow>();
        if (owed <= 0 || installment <= 0 || firstDue is not { } fd) return rows;
        var bal = owed;
        for (var i = 0; i < max && bal > 0.005m; i++)
        {
            var interest = R2(bal * (ratePct / 100 / 12));
            if (installment <= interest) break;
            var payment = Math.Min(installment, R2(bal + interest));
            var principal = R2(payment - interest);
            bal = Math.Max(0, R2(bal - principal));
            rows.Add(new LoanScheduleRow(DueDateIn(fd.Year, fd.Month - 1 + i, fd.Day), payment, interest, principal, bal));
        }
        return rows;
    }

    // ---------- credit cards (credit-cards.ts) ----------
    public static DateOnly LastStatementDate(int day, DateOnly today)
    {
        var thisMonth = DueDateIn(today.Year, today.Month - 1, day);
        return thisMonth <= today ? thisMonth : DueDateIn(today.Year, today.Month - 2, day);
    }

    public CardStatusModel CardStatus(CashBook cb)
    {
        var owed = CashBookBalance(cb.Id);
        var limit = cb.CreditLimit;
        var used = limit != 0 ? owed / limit * 100 : 0;
        var st = S.CardStatements.Where(s => s.CashBookId == cb.Id).OrderByDescending(s => s.StatementDate).FirstOrDefault();
        var state = "not_set"; DateOnly? dueDate = null; decimal due = 0;
        if (st != null)
        {
            var paid = S.Payments.Where(p => p.ToType == PartyType.CashBook && p.ToId == cb.Id && p.Date >= st.StatementDate).Sum(p => p.Amount);
            due = R2(Math.Max(0, st.Amount - paid));
            dueDate = st.DueDate;
            var days = DaysBetween(Today, st.DueDate);
            state = due <= 0.005m ? "paid" : days < 0 ? "overdue" : days <= 5 ? "due_soon" : "due";
        }
        else if (cb.StatementDay is > 0) state = "no_statement";
        return new CardStatusModel(cb, owed, limit, R2(limit - owed), used, st, state, due, dueDate, cb.AlertPercent is > 0 && used >= cb.AlertPercent);
    }

    // ---------- expiry & alerts ----------
    public List<ExpiryItem> ExpiryItems()
    {
        var items = new List<ExpiryItem>();
        ExpiryItem make(string g, string owner, string link, string doc, string number, DateOnly? exp, string phone) =>
            new(g, owner, link, doc, number, exp, phone, exp is { } e ? DaysBetween(Today, e) : null);
        var companies = S.Companies.ToDictionary(c => c.Id);
        foreach (var d in S.EntityDocuments.Where(d => !d.Archived))
        {
            var name = d.Type == "Other" ? (d.CustomName == "" ? "Other" : d.CustomName) : d.Type;
            if (d.OwnerType == "company" && companies.TryGetValue(d.OwnerId, out var c))
            {
                var phone = c.CustomerId is { } cid && _cust.TryGetValue(cid, out var cu) ? cu.Phone : "";
                items.Add(make("Company", c.Name, $"/companies?id={c.Id}", name, d.DocNumber, d.ExpiryDate, phone));
            }
            else if (d.OwnerType == "employee" && S.CompanyEmployees.FirstOrDefault(e => e.Id == d.OwnerId) is { } emp)
            {
                var co = companies.GetValueOrDefault(emp.CompanyId)?.Name ?? "";
                items.Add(make("Employee", $"{emp.Name} ({co})", $"/employees?id={emp.Id}", name, d.DocNumber, d.ExpiryDate, emp.Phone));
            }
        }
        var lines = S.InvoiceLines.Where(l => l.ExpiryDate != null).ToLookup(l => l.InvoiceId);
        foreach (var inv in S.Invoices.Where(i => i.Kind == InvoiceKind.Invoice && i.Status != InvoiceStatus.Void))
            foreach (var l in lines[inv.Id])
            {
                var cu = inv.CustomerId is { } cid ? _cust.GetValueOrDefault(cid) : null;
                items.Add(make("Invoice", cu?.Name ?? (inv.WalkIn == "" ? "Walk-in" : inv.WalkIn), $"/invoices/{inv.Id}", l.Description, inv.No, l.ExpiryDate, cu?.Phone ?? ""));
            }
        foreach (var s in S.Staff.Where(s => s.Status != "left"))
            foreach (var (label, date) in StaffDocs(s))
                items.Add(make("Staff", s.Name, "/hr", label, "", date, s.Phone));
        foreach (var d in S.OfficeDocuments.Where(d => !d.Archived && d.ExpiryDate != null))
            items.Add(make("Office", S.Settings.BusinessName, "/office", d.DocType, d.Number, d.ExpiryDate, ""));
        return items.OrderBy(i => i.Expiry ?? DateOnly.MaxValue).ToList();
    }

    public static IEnumerable<(string Label, DateOnly Date)> StaffDocs(Staff s)
    {
        if (s.PassportExpiry is { } a) yield return ("Passport", a);
        if (s.VisaExpiry is { } b) yield return ("Visa", b);
        if (s.EmiratesIdExpiry is { } c) yield return ("Emirates ID", c);
        if (s.LabourCardExpiry is { } d) yield return ("Labour card", d);
        if (s.InsuranceExpiry is { } e) yield return ("Insurance", e);
    }

    /// <param name="userId">Whose reminders to include (plus those for everyone).</param>
    public List<Alert> Alerts(Guid? userId = null)
    {
        var t = Today;
        var outList = new List<Alert>();
        var warn = S.Settings.ExpiryWarningDays > 0 ? S.Settings.ExpiryWarningDays : 30;
        foreach (var cb in S.CashBooks.Where(c => c.Type == CashBookType.Credit))
        {
            var s = CardStatus(cb);
            if (s.State == "overdue") outList.Add(new("neg", $"Card {cb.Name}: {s.Due:N2} overdue since {s.DueDate:dd/MM/yyyy}", "/cards", "banking", Roles.Office));
            else if (s.State == "due_soon") outList.Add(new("warn", $"Card {cb.Name}: {s.Due:N2} due {s.DueDate:dd/MM/yyyy}", "/cards", "banking", Roles.Office));
            if (s.Alert) outList.Add(new("warn", $"Card {cb.Name} is {Math.Round(s.UsedPercent)}% used", "/cards", "banking", Roles.Office));
        }
        // Warnings (19 Dec 2026): a bank below zero, a card with no limit / minus owed / over limit, jobs that lose money.
        foreach (var cb in S.CashBooks.Where(c => c.Type == CashBookType.Debit && !c.IsCustomerCard && !c.IsServiceAgentCard))
        {
            var b = CashBookBalance(cb.Id);
            if (b < -0.005m) outList.Add(new("neg", $"{cb.Name} is below zero ({b:N2}) — money coming in or the opening balance is missing", $"/cash-books/{cb.Id}", "money", Roles.Office));
        }
        foreach (var cb in S.CashBooks.Where(c => c.Type == CashBookType.Credit && !c.IsCustomerCard && !c.IsServiceAgentCard))
        {
            var owed = CashBookBalance(cb.Id);
            if (owed < -0.005m) outList.Add(new("neg", $"Card {cb.Name} shows minus {-owed:N2} owed — the opening balance or limit is probably missing", "/cards", "banking", Roles.Office));
            else if (cb.CreditLimit <= 0 && owed > 0.005m) outList.Add(new("warn", $"Card {cb.Name}: no credit limit set ({owed:N2} used)", "/cards", "banking", Roles.Office));
            else if (cb.CreditLimit > 0 && owed > cb.CreditLimit + 0.005m) outList.Add(new("neg", $"Card {cb.Name} is over its limit ({owed:N2} of {cb.CreditLimit:N2}) — a card payment may be missing", "/cards", "banking", Roles.Office));
        }
        {
            var since = t.AddDays(-30);
            var lossJobs = Live.Where(r => r.Date >= since && Profit(r) < -0.005m).ToList();
            if (lossJobs.Count > 0)
            {
                var noComm = lossJobs.Count(r => r.AgentCommission == 0 && r.CusDiscount > 0);
                outList.Add(new("warn", $"{lossJobs.Count} job(s) lost money in the last 30 days (total {-lossJobs.Sum(Profit):N2}){(noComm > 0 ? $" — {noComm} have commission 0, check if it was forgotten" : "")}", "/data-pool", "daily", Roles.Finance));
            }
        }
        foreach (var cb in S.CashBooks.Where(c => c.Type == CashBookType.Loan))
        {
            var v = LoanView(cb);
            if (v.Status == "overdue") outList.Add(new("neg", $"Loan {cb.Name}: instalment overdue ({v.NextDue:dd/MM/yyyy})", "/loans", "banking", Roles.Office));
            else if (v.Status == "due") outList.Add(new("warn", $"Loan {cb.Name}: instalment due {v.NextDue:dd/MM/yyyy}", "/loans", "banking", Roles.Office));
        }
        foreach (var c in S.ChequesIn.Where(c => c.Status == "in_hand" && c.ChequeDate <= t))
            outList.Add(new("warn", $"Cheque {c.ChequeNo} from {PartyName(PartyType.Customer, c.CustomerId)} ({c.Amount:N2}) can be deposited", "/office?tab=chqin", "office", Roles.Office));
        foreach (var c in S.ChequesOut.Where(c => c.Status == "issued" && c.ChequeDate <= t.AddDays(3)))
        {
            var bal = CashBookBalance(c.CashBookId);
            outList.Add(new(bal < c.Amount ? "neg" : "warn", $"Issued cheque {c.ChequeNo} to {c.Payee} ({c.Amount:N2}) dated {c.ChequeDate:dd/MM/yyyy}" + (bal < c.Amount ? $" — {PartyName(PartyType.CashBook, c.CashBookId)} has only {bal:N2}" : ""), "/office?tab=chqout", "office", Roles.Office));
        }
        foreach (var d in S.OfficeDocuments.Where(d => !d.Archived && d.ExpiryDate != null))
        {
            var k = DaysBetween(t, d.ExpiryDate!.Value);
            if (k <= (d.RemindDays > 0 ? d.RemindDays : 30)) outList.Add(new(k < 0 ? "neg" : "warn", $"{d.DocType} {(k < 0 ? "expired" : "expires")} {d.ExpiryDate:dd/MM/yyyy}", "/office?tab=docs", "office", Roles.Office));
        }
        foreach (var r in S.Rents.Where(r => !r.Archived))
        {
            var k = DaysBetween(t, r.EndDate);
            if (k <= (r.RemindDays > 0 ? r.RemindDays : 60)) outList.Add(new(k < 0 ? "neg" : "warn", $"Rent contract {r.Property} ends {r.EndDate:dd/MM/yyyy}", "/office?tab=rent", "office", Roles.Office));
        }
        foreach (var b in S.Bills.Where(b => !b.Archived))
        {
            var k = DaysBetween(t, b.NextDue);
            if (k <= (b.RemindDays > 0 ? b.RemindDays : 3)) outList.Add(new(k < 0 ? "neg" : "warn", $"Bill {b.Name}: {b.Amount:N2} due {b.NextDue:dd/MM/yyyy}", "/office?tab=bills", "office", Roles.Office));
        }
        var p = VatPeriodOf(MonthStart(t).AddDays(-1), S.Settings.VatQuarterEndMonth is >= 1 and <= 12 ? S.Settings.VatQuarterEndMonth : 3);
        if (S.Settings.Trn != "" && !S.VatReturns.Any(v => v.PeriodEnd == p.End && v.FiledOn != null) && t > p.End && DaysBetween(t, p.Due) <= 20)
            outList.Add(new(DaysBetween(t, p.Due) < 0 ? "neg" : "warn", $"VAT return {p.Label} due {p.Due:dd/MM/yyyy}", "/vat", "vat", Roles.Finance));
        var overdueWork = S.Records.Count(r => r.InvoiceId != null && r.WorkStatus != WorkStatus.Completed && r.DueDate < t && Counted(r));
        if (overdueWork > 0) outList.Add(new("neg", $"{overdueWork} work item(s) past their deadline", "/work?show=overdue", "daily", Roles.All));
        var exp = ExpiryItems().Count(x => x.Group != "Staff" && x.Group != "Office" && x.Days <= warn);
        if (exp > 0) outList.Add(new("warn", $"{exp} document(s) expired or expiring within {warn} days", $"/expiry?days={warn}", "reports", Roles.Office));
        foreach (var st in S.Staff.Where(s => s.Status != "left"))
            foreach (var (label, date) in StaffDocs(st))
            {
                var k = DaysBetween(t, date);
                if (k <= 60) outList.Add(new(k < 0 ? "neg" : "warn", $"{st.Name}: {label} {(k < 0 ? "expired" : "expires")} {date:dd/MM/yyyy}", "/hr", "hr", Roles.Managers));
            }
        var pend = S.Records.Count(r => r.Status is RecordStatus.Pending or RecordStatus.ManagerApproved);
        if (S.Settings.Approvals && pend > 0) outList.Add(new("info", $"{pend} entr{(pend == 1 ? "y" : "ies")} waiting for approval", "/data-pool?status=waiting", "daily", Roles.Managers));
        foreach (var r in S.Reminders.Where(r => !r.Done && r.Date <= t && (r.UserId == null || r.UserId == userId))) outList.Add(new("info", $"Reminder: {r.Title}" + (r.Amount is { } a ? $" ({a:N2})" : ""), "/lists/reminders", "core", Roles.All));
        foreach (var e in S.Enquiries.Where(e => e.FollowUp <= t && e.Status is not ("won" or "lost"))) outList.Add(new("info", $"Follow up enquiry: {e.Name} ({e.Service})", "/lists/enquiries", "sales", Roles.Office));
        foreach (var l in S.Leave.Where(l => l.Status == "requested"))
            outList.Add(new("info", $"Leave request: {PartyName(PartyType.Staff, l.StaffId)} {l.Start:dd/MM/yyyy}–{l.End:dd/MM/yyyy}", "/hr?tab=leave", "hr", Roles.Managers));
        return outList;
    }
}
