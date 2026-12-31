using ProBookz.Application;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using Record = ProBookz.Domain.Entities.Record;

namespace ProBookz.Tests;

/// <summary>
/// P03: the effects of one entry against the locked reference cases of Set 04 (Golden_Fixtures, copied unchanged). The expected numbers come from the
/// workbook, not from this code. Finance has not signed them yet.
/// </summary>
public class MoneyEngineTests
{
    private static readonly DateOnly Day = new(2026, 12, 10);

    private static List<Dictionary<string, string>> Fixture(string name)
    {
        using var r = new StreamReader(typeof(MoneyEngineTests).Assembly.GetManifestResourceStream(name)!);
        var lines = r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var head = lines[0].TrimStart('\uFEFF').Split(',');
        return lines.Skip(1).Select(l => head.Zip(l.Split(',')).ToDictionary(x => x.First, x => x.Second)).ToList();
    }

    public static TheoryData<string> Cases() => new(Fixture("Sales_Workbook_Reference_Cases").Select(c => c["case_id"]));

    [Fact] public void All_28_and_15_reference_cases_are_there() { Assert.Equal(28, Cases().Count); Assert.Equal(15, Fixture("VAT_Workbook_Reference_Cases").Count); }

    [Theory, MemberData(nameof(Cases))]
    public void Entry_has_the_reference_effects(string id)
    {
        var c = Fixture("Sales_Workbook_Reference_Cases").Single(x => x["case_id"] == id);
        decimal n(string k) => decimal.Parse(c[k]);
        var customer = new Customer { Name = "Customer" };
        var agent = new Agent { Name = "Agent", CommissionSettlement = c["agent_settlement"] == "" ? "deducted" : c["agent_settlement"] };
        var book = new CashBook { Name = "Book", Type = CashBookType.Debit, IsCustomerCard = c["book_type"] == "Customer's card", IsServiceAgentCard = c["book_type"] == "Agent's card" };
        var r = new Record
        {
            Date = Day, CustomerId = customer.Id, Amount = n("government_fee"), ServiceCharge = n("service_net"), CusDiscount = n("discount_net"), VatAmount = n("expected_vat"),
            AgentCommission = n("agent_commission"), AgentFee = n("agent_fee"), AgentId = c["agent_settlement"] != "" ? agent.Id : null, CashBookId = c["book_type"] == "None" ? null : book.Id,
            Status = c["approval_status"], InvoiceId = c["entry_route"].StartsWith("Quick") ? Guid.NewGuid() : null, WorkStatus = c["work_status"], CompletedOn = c["work_status"] == "completed" ? Day : null,
        };
        var l = new Ledger(new LedgerSnapshot { Settings = new TenantSettings(), Customers = [customer], Agents = [agent], CashBooks = [book], Records = [r] }, Day);

        var e = l.Effect(r);
        Assert.Equal((n("expected_customer_due"), n("expected_company_book_outflow_unsigned"), n("expected_agent_payable"), n("expected_agent_receivable")),
            (e.Customer, -e.Book, e.AgentPayable, e.AgentReceivable));
        Assert.Equal(n("expected_vat_report"), l.VatFor(Day, Day).Output);
        Assert.Equal(n("expected_recognized_profit"), l.BusinessPl(Day, Day).Profit);
        Assert.Equal(0, e.Difference);

        // the balances that the reports show come from the same effects
        Assert.Equal((e.Customer, e.Book), (l.CustomerBalance(customer.Id), l.CashBookBalance(book.Id)));
        Assert.Equal((e.AgentPayable, e.AgentReceivable), (l.AgentBalanceOf(agent.Id).Payable, l.AgentBalanceOf(agent.Id).Receivable));
        Assert.Equal(r.Status == RecordStatus.Rejected ? 0 : l.CustTotal(r), l.Check(Day, Day).Entries.Single().Effect.Customer);

        if (Fixture("VAT_Workbook_Reference_Cases").FirstOrDefault(x => x["case_id"] == id) is { } vat)
        {
            Assert.Equal(decimal.Parse(vat["provisional_output_vat"]), e.Vat);
            // the workbook counts only supplies with VAT as taxable, so T24 is 0
            Assert.Equal(decimal.Parse(vat["provisional_taxable_supplies"]), r.VatAmount == 0 ? 0 : r.ServiceCharge - r.CusDiscount);
        }
    }

    [Theory]
    [InlineData("own", "deducted"), InlineData("customer", "deducted"), InlineData("agent", "deducted"), InlineData("agent", "deferred"), InlineData("own", "deferred"), InlineData("customer", "deferred")]
    public void What_comes_in_is_what_goes_out_plus_vat_and_profit(string card, string settlement)
    {
        // every combination of present and missing amounts, also fee-only rows and a discount above the service charge without VAT
        decimal[] some = [0, 0.01m, 33.33m, 1234.56m];
        var agent = new Agent { CommissionSettlement = settlement };
        var book = new CashBook { Type = CashBookType.Debit, IsCustomerCard = card == "customer", IsServiceAgentCard = card == "agent" };
        var l = new Ledger(new LedgerSnapshot { Settings = new TenantSettings(), Agents = [agent], CashBooks = [book] }, Day);
        foreach (var fee in some) foreach (var service in some) foreach (var discount in some) foreach (var commission in some) foreach (var agentFee in some)
        {
            var r = new Record { Amount = fee, ServiceCharge = service, CusDiscount = discount, VatAmount = Calc.R2(Math.Max(0, service - discount) * 0.05m), AgentCommission = commission, AgentFee = agentFee, AgentId = agent.Id, CashBookId = book.Id };
            Assert.Equal(0, l.Effect(r).Difference);
            Assert.Equal(service - discount + commission - agentFee, l.Effect(r).Profit);
        }
    }

    [Fact]
    public void Missing_accounts_are_named_and_not_guessed()
    {
        var card = new CashBook { IsServiceAgentCard = true };
        var l = new Ledger(new LedgerSnapshot { Settings = new TenantSettings(), CashBooks = [card] }, Day);
        Assert.Contains("no agent is chosen", Assert.Single(l.ProblemsOf(new Record { CustomerId = Guid.NewGuid(), Amount = 100, CashBookId = card.Id })));
        Assert.Contains("without an agent", Assert.Single(l.ProblemsOf(new Record { CustomerId = Guid.NewGuid(), AgentCommission = 10 })));
        Assert.Contains("No customer", Assert.Single(l.ProblemsOf(new Record { ServiceCharge = 10 })));
        var noBook = new Record { CustomerId = Guid.NewGuid(), Amount = 100 };
        Assert.Contains("No cash book", Assert.Single(l.ProblemsOf(noBook)));
        Assert.Equal((100m, 100m, 0m), (l.Effect(noBook).Customer, l.Effect(noBook).FeeNotPaid, l.Effect(noBook).Difference));
        Assert.Empty(l.ProblemsOf(new Record { Status = RecordStatus.Rejected, Amount = 100 }));
    }

    [Fact]
    public void Wrong_amounts_are_refused_but_old_rows_stay_editable()
    {
        Assert.Null(EntryRules.Problem(new Record { Amount = 100, CusDiscount = 20 }, null)); // more discount than service, no VAT: known from the customer's own files
        Assert.Contains("can't be negative", EntryRules.Problem(new Record { Amount = -1 }, null));
        Assert.Contains("too large", EntryRules.Problem(new Record { ServiceCharge = 1_000_000_000m }, null));
        Assert.Contains("VAT would be negative", EntryRules.Problem(new Record { CusDiscount = 20, VatAmount = -1 }, null));
        var old = new Record { CusDiscount = 20, VatAmount = -1, Amount = -5 };
        var now = old.Copy(); now.Application = "New name";
        Assert.Null(EntryRules.Problem(now, old));
        now.Amount = -6;
        Assert.NotNull(EntryRules.Problem(now, old));
    }

    /// <summary>W06: two lines of one invoice, a rejection, one line finished later, approval later. Expected numbers are worked out by hand in the comments.</summary>
    [Fact]
    public void Dates_stay_apart_and_a_cutoff_can_be_repeated()
    {
        DateOnly d(int m, int day) => new(2026, m, day);
        DateTimeOffset at(int m, int day) => new(2026, m, day, 6, 0, 0, TimeSpan.Zero);
        var cust = new Customer { Name = "Customer" };
        var bank = new CashBook { Name = "Bank", Type = CashBookType.Debit, OpeningBalance = 1000 };
        var inv = new Invoice { No = "INV-1", Date = d(10, 28), CustomerId = cust.Id };
        Record line(decimal fee, decimal service, DateOnly? done, string status) => new()
        {
            Kind = RecordKind.InvoiceLine, InvoiceId = inv.Id, InvoiceLineId = Guid.NewGuid(), TxnNo = "INV-1", Date = inv.Date, CustomerId = cust.Id, CashBookId = bank.Id, Amount = fee,
            ServiceCharge = service, WorkStatus = done == null ? WorkStatus.Pending : WorkStatus.Completed, CompletedOn = done, Status = status, SubmitDate = at(10, 28),
        };
        var first = line(200, 100, d(10, 30), RecordStatus.CfoApproved);   // done in October, approved in November
        (first.ManagerApprovedAt, first.FinalApprovedAt) = (at(10, 31), at(11, 3));
        var second = line(300, 50, d(11, 5), RecordStatus.Pending);        // done in November
        var third = line(400, 70, d(10, 29), RecordStatus.Rejected);       // rejected
        third.RejectedAt = at(11, 4);
        var pay = new Payment { Date = d(10, 29), FromType = PartyType.Customer, FromId = cust.Id, ToType = PartyType.CashBook, ToId = bank.Id, Amount = 400, No = "PAY-1" };
        pay.Allocations = [new PaymentAllocation { PaymentId = pay.Id, TargetId = inv.Id, Amount = 400 }];
        var l = new Ledger(new LedgerSnapshot { Settings = new TenantSettings(), Customers = [cust], CashBooks = [bank], Invoices = [inv], Records = [first, second, third], Payments = [pay] }, d(12, 1));

        var oct = l.Check(d(10, 1), d(10, 31));
        // customer: 300 + 350 billed − 400 paid = 250; bank: 1000 − 500 + 400 = 900
        Assert.Equal((250m, -100m), (oct.Accounts[0].Closing, oct.Accounts[1].Entries + oct.Accounts[1].Payments));
        Assert.All(oct.Accounts, a => Assert.Equal(0, a.Difference));
        Assert.Equal(900m, l.AsOf(d(10, 31)).CashBookBalance(bank.Id));
        // income at the cutoff: only the first line is done (100); the report of today moves the second line into October (150)
        Assert.Equal((100m, 150m, 100m, 50m), (oct.Income.ByEntryDateAtCutoff, oct.Income.ByEntryDate, oct.Income.ByCompletionDate, oct.Income.NotFinishedAtCutoff));
        // 350 is billed and not done; the 400 paid covers the finished 300 first, so 100 is held in advance and 250 is not paid
        Assert.Equal(new UnfinishedWork(350, 100, 250), oct.Unfinished);
        Assert.Equal(["final approval", "rejected", "work finished"], oct.LateChanges.Select(x => x.What).Order());
        Assert.Equal(RecordStatus.ManagerApproved, l.AsOf(d(10, 31)).S.Records.Single(r => r.Id == first.Id).Status);

        // two neighbouring months together count everything once
        var nov = l.Check(d(11, 1), d(11, 30));
        Assert.Equal(50m, nov.Income.ByCompletionDate);
        Assert.Equal(oct.Income.ByCompletionDate + nov.Income.ByCompletionDate, l.Check(d(10, 1), d(11, 30)).Income.ByCompletionDate);
        Assert.Equal(oct.Accounts[0].Closing, nov.Accounts[0].Opening);
        // the rows themselves were not changed by looking back
        Assert.Equal((WorkStatus.Completed, d(11, 5), RecordStatus.CfoApproved), (second.WorkStatus, second.CompletedOn, first.Status));
    }

    [Fact]
    public void Fixed_commission_on_open_work_is_shown_apart()
    {
        // P7: supplied behaviour, waiting for the owner's decision (PB-D05)
        var c = new Customer { Name = "Customer" };
        var group = new ReferralGroup { To = "Referrer", Type = "fixed", PerEntry = 20, CustomerIds = [c.Id] };
        Record rec(string status) => new() { InvoiceId = Guid.NewGuid(), Date = Day, CustomerId = c.Id, ServiceCharge = 100, WorkStatus = status, CompletedOn = status == WorkStatus.Completed ? Day : null };
        var pl = new Ledger(new LedgerSnapshot { Settings = new TenantSettings(), Customers = [c], ReferralGroups = [group], Records = [rec(WorkStatus.Pending), rec(WorkStatus.Completed)] }, Day).BusinessPl(Day, Day);
        Assert.Equal((100m, 40m, 20m, 60m), (pl.Profit, pl.Referral, pl.ReferralNotFinished, pl.Net));
    }

    [Fact]
    public void Approval_steps_follow_one_order()
    {
        var (user, now) = (Guid.NewGuid(), DateTimeOffset.UtcNow);
        var r = new Record { Status = RecordStatus.Pending };
        r.Approve(user, now);
        Assert.Equal((RecordStatus.ManagerApproved, now, null), (r.Status, r.ManagerApprovedAt!.Value, r.FinalApprovedAt));
        r.Approve(user, now);
        Assert.Equal(RecordStatus.CfoApproved, r.Status);
        Assert.Throws<InvalidOperationException>(() => r.Approve(user, now));
        r.Reject(user, now, "wrong");
        Assert.Throws<InvalidOperationException>(() => r.Approve(user, now));
        r.Restore(RecordStatus.Pending);
        Assert.Equal((RecordStatus.Pending, "", null, null, null), (r.Status, r.RejectReason, r.ManagerApprovedAt, r.FinalApprovedAt, r.RejectedAt));
    }
}
