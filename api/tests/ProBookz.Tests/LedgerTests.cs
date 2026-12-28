using ProBookz.Api.Features;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using Record = ProBookz.Domain.Entities.Record;

namespace ProBookz.Tests;

public class LedgerTests
{
    private static readonly DateOnly Today = new(2026, 12, 18);

    private static (Ledger L, LedgerSnapshot S) Make(Action<LedgerSnapshot>? fill = null)
    {
        var s = new LedgerSnapshot { Settings = new TenantSettings() };
        fill?.Invoke(s);
        return (new Ledger(s, Today), s);
    }

    [Fact]
    public void Profit_is_commission_minus_discount_minus_fee_plus_service()
    {
        var r = new Record { AgentCommission = 50, CusDiscount = 10, AgentFee = 5, ServiceCharge = 100 };
        Assert.Equal(135m, Ledger.Profit(r));
    }

    [Fact]
    public void Invoice_line_profit_counts_only_when_work_is_completed()
    {
        var r = new Record { InvoiceId = Guid.NewGuid(), ServiceCharge = 100, WorkStatus = WorkStatus.Pending };
        Assert.Equal(0m, Ledger.RecognizedProfit(r));
        r.WorkStatus = WorkStatus.Completed;
        Assert.Equal(100m, Ledger.RecognizedProfit(r));
    }

    [Fact]
    public void Customer_card_govt_fee_is_not_charged_to_the_customer()
    {
        var card = new CashBook { Name = "Customer card", IsCustomerCard = true };
        var (l, _) = Make(s => s.CashBooks.Add(card));
        var r = new Record { Amount = 500, ServiceCharge = 100, CusDiscount = 10, VatAmount = 4.5m, CashBookId = card.Id };
        Assert.Equal(94.5m, l.CustTotal(r));
        r.CashBookId = null;
        Assert.Equal(594.5m, l.CustTotal(r));
    }

    [Fact]
    public void Cash_book_balance_moves_with_fees_payments_and_expenses()
    {
        var cash = new CashBook { Name = "Cash", Type = CashBookType.Debit, OpeningBalance = 1000 };
        var cust = new Customer { Name = "Al Noor" };
        var (l, _) = Make(s =>
        {
            s.CashBooks.Add(cash); s.Customers.Add(cust);
            s.Records.Add(new Record { Date = Today, CashBookId = cash.Id, CustomerId = cust.Id, Amount = 200 });
            s.Payments.Add(new Payment { Date = Today, FromType = PartyType.Customer, FromId = cust.Id, ToType = PartyType.CashBook, ToId = cash.Id, Amount = 300 });
            s.Expenses.Add(new Expense { Date = Today, PaidFromType = PartyType.CashBook, PaidFromId = cash.Id, Amount = 100 });
        });
        Assert.Equal(1000m, l.CashBookBalance(cash.Id));
        Assert.Equal(1000m, l.CashBookBalance(cash.Id, Today.AddDays(-1)));
    }

    [Fact]
    public void Credit_card_balance_is_amount_owed()
    {
        var card = new CashBook { Name = "Visa", Type = CashBookType.Credit, CreditLimit = 5000, OpeningBalance = 4000 };
        var (l, _) = Make(s =>
        {
            s.CashBooks.Add(card);
            s.Records.Add(new Record { Date = Today, CashBookId = card.Id, Amount = 500 });
        });
        Assert.Equal(1500m, l.CashBookBalance(card.Id));
    }

    [Fact]
    public void Rejected_rows_do_not_count()
    {
        var cash = new CashBook { Name = "Cash", OpeningBalance = 100 };
        var (l, _) = Make(s =>
        {
            s.CashBooks.Add(cash);
            s.Records.Add(new Record { Date = Today, CashBookId = cash.Id, Amount = 50, Status = RecordStatus.Rejected });
        });
        Assert.Equal(100m, l.CashBookBalance(cash.Id));
    }

    [Fact]
    public void Agent_three_cases()
    {
        var own = new CashBook { Name = "Cash" };
        var agentCard = new CashBook { Name = "Agent card", IsServiceAgentCard = true };
        var deducted = new Agent { Name = "Amer", CommissionSettlement = "deducted" };
        var deferred = new Agent { Name = "Tasheel", CommissionSettlement = "deferred" };
        var (l, _) = Make(s =>
        {
            s.CashBooks.AddRange([own, agentCard]); s.Agents.AddRange([deducted, deferred]);
            s.Records.Add(new Record { Date = Today, AgentId = deducted.Id, CashBookId = own.Id, Amount = 300, AgentCommission = 50, AgentFee = 10 });
            s.Records.Add(new Record { Date = Today, AgentId = deducted.Id, CashBookId = agentCard.Id, Amount = 300, AgentCommission = 50 });
            s.Records.Add(new Record { Date = Today, AgentId = deferred.Id, CashBookId = agentCard.Id, Amount = 300, AgentCommission = 50 });
        });
        var a = l.AgentBalanceOf(deducted.Id);
        Assert.Equal(250m, a.Payable);   // agent card, commission deducted
        Assert.Equal(40m, a.Receivable); // own cash book: commission − fee
        var b = l.AgentBalanceOf(deferred.Id);
        Assert.Equal(300m, b.Payable);
        Assert.Equal(50m, b.Receivable);
    }

    [Fact]
    public void Agent_fee_on_agent_card_is_owed_to_the_agent()
    {
        // Tasheel 76.14 on the agent's card, commission 60, agent fee 5, discount 47.
        var agentCard = new CashBook { Name = "Agent card", IsServiceAgentCard = true };
        var deducted = new Agent { Name = "Bright Vision", CommissionSettlement = "deducted" };
        var deferred = new Agent { Name = "Tasheel", CommissionSettlement = "deferred" };
        var (l, _) = Make(s =>
        {
            s.CashBooks.Add(agentCard); s.Agents.AddRange([deducted, deferred]);
            s.Records.Add(new Record { Date = Today, AgentId = deducted.Id, CashBookId = agentCard.Id, Amount = 76.14m, AgentCommission = 60, AgentFee = 5, CusDiscount = 47 });
            s.Records.Add(new Record { Date = Today, AgentId = deferred.Id, CashBookId = agentCard.Id, Amount = 76.14m, AgentCommission = 60, AgentFee = 5, CusDiscount = 47 });
        });
        Assert.Equal(21.14m, l.AgentBalanceOf(deducted.Id).Payable); // 76.14 − 60 + 5
        Assert.Equal(81.14m, l.AgentBalanceOf(deferred.Id).Payable); // 76.14 + 5
        Assert.Equal(60m, l.AgentBalanceOf(deferred.Id).Receivable);
        // Customer pays 29.14, we pay the agent 21.14: 8 left = profit 8.
        Assert.Equal(8m, Ledger.Profit(new Record { AgentCommission = 60, AgentFee = 5, CusDiscount = 47 }));
    }

    [Fact]
    public void Customer_payments_settle_oldest_bills_first()
    {
        var cust = new Customer { Name = "Bright Star" };
        var r1 = new Record { Date = Today.AddDays(-10), CustomerId = cust.Id, ServiceCharge = 100, TxnNo = "BILL-1" };
        var r2 = new Record { Date = Today.AddDays(-5), CustomerId = cust.Id, ServiceCharge = 100, TxnNo = "BILL-2" };
        var (l, _) = Make(s =>
        {
            s.Customers.Add(cust); s.Records.AddRange([r1, r2]);
            s.Payments.Add(new Payment { Date = Today, FromType = PartyType.Customer, FromId = cust.Id, ToType = PartyType.CashBook, ToId = Guid.NewGuid(), Amount = 150 });
        });
        var a = l.Allocate(cust.Id);
        Assert.Equal(0m, a.Outstanding.GetValueOrDefault(r1.Id));
        Assert.Equal(50m, a.Outstanding.GetValueOrDefault(r2.Id));
        Assert.Equal(50m, l.CustomerBalance(cust.Id));
    }

    [Fact]
    public void Credit_limit_blocks_or_warns()
    {
        var c = new Customer { Name = "Green Leaf", CreditLimit = 100, CreditMode = "block" };
        var (l, _) = Make(s => s.Customers.Add(c));
        Assert.Null(l.CreditCheck(c.Id, 100));
        Assert.True(l.CreditCheck(c.Id, 101)!.Block);
        c.CreditMode = "warn";
        Assert.False(l.CreditCheck(c.Id, 101)!.Block);
    }

    [Fact]
    public void Business_pl_takes_referral_and_expenses_and_keeps_vat_out()
    {
        var cust = new Customer { Name = "A" };
        var (l, _) = Make(s =>
        {
            s.Customers.Add(cust);
            s.Records.Add(new Record { Date = Today, CustomerId = cust.Id, ServiceCharge = 200 });
            s.Expenses.Add(new Expense { Date = Today, Amount = 105, VatAmount = 5, Category = "Stationery" });
            s.Expenses.Add(new Expense { Date = Today, Amount = 1000, Type = ExpenseType.OwnerWithdrawal });
            s.ReferralGroups.Add(new ReferralGroup { Name = "Ali", PerEntry = 20, CustomerIds = [cust.Id] });
        });
        var pl = l.BusinessPl(Today, Today);
        Assert.Equal(200m, pl.Profit);
        Assert.Equal(20m, pl.Referral);
        Assert.Equal(100m, pl.ExpenseTotal);
        Assert.Equal(80m, pl.Net);
    }

    [Theory]
    [InlineData("2026-05-10", 3, "2026-04-01", "2026-06-30")]
    [InlineData("2026-01-15", 3, "2026-01-01", "2026-03-31")]
    [InlineData("2026-12-18", 2, "2026-12-01", "2027-02-28")]
    public void Vat_quarter(string date, int endMonth, string start, string end)
    {
        var p = Ledger.VatPeriodOf(DateOnly.Parse(date), endMonth);
        Assert.Equal(DateOnly.Parse(start), p.Start);
        Assert.Equal(DateOnly.Parse(end), p.End);
    }

    [Fact]
    public void Vat_on_service_charge_only_and_input_vat_claimed()
    {
        var (l, _) = Make(s =>
        {
            s.Records.Add(new Record { Date = Today, Amount = 1000, ServiceCharge = 100, CusDiscount = 10, VatAmount = 4.5m });
            s.Expenses.Add(new Expense { Date = Today, Amount = 21, VatAmount = 1 });
        });
        var v = l.VatFor(Today, Today);
        Assert.Equal(4.5m, v.Output);
        Assert.Equal(90m, v.Taxable);
        Assert.Equal(1m, v.Input);
        Assert.Equal(3.5m, v.Net);
    }

    [Fact]
    public void Loan_schedule_is_reducing_balance()
    {
        var rows = Ledger.LoanSchedule(10000, 12, 1000, new DateOnly(2027, 1, 5));
        Assert.Equal(100m, rows[0].Interest);
        Assert.Equal(900m, rows[0].Principal);
        Assert.Equal(9100m, rows[0].Balance);
        Assert.Equal(0m, rows[^1].Balance);
    }

    [Fact]
    public void Invoice_totals_vat_on_service_minus_discount_govt_fee_without_vat()
    {
        var inv = new Invoice
        {
            VatApplicable = true, VatRate = 5,
            Lines = [new InvoiceLine { Qty = 1, GovFee = 100, ServiceFee = 150, Discount = 0 }],
        };
        InvoiceService.Totals(inv);
        Assert.Equal(7.5m, inv.Vat);
        Assert.Equal(257.5m, inv.Total);
    }

    [Fact]
    public void Vat_inclusive_amount_is_split()
    {
        Assert.Equal(150m, Calc.NetOfVat(157.5m, 5));
    }
}

public class HrTests
{
    private static readonly TenantSettings Settings = new() { HrOvertimeRate = 1.25m, HrWorkHoursPerDay = 8 };

    [Fact]
    public void Absence_is_gross_over_30_per_day()
    {
        var l = Hr.ComputeLine(new PayrollLine { Basic = 2000, Housing = 1000, Transport = 500, Food = 200, AbsentDays = 1 }, Settings);
        Assert.Equal(123.33m, l.AbsenceDeduction);
        Assert.Equal(3576.67m, l.Net);
    }

    [Fact]
    public void Overtime_is_on_basic()
    {
        var l = Hr.ComputeLine(new PayrollLine { Basic = 3000, OvertimeHours = 4 }, Settings);
        Assert.Equal(62.5m, l.OvertimeAmount);
        Assert.Equal(3062.5m, l.Net);
    }

    [Fact]
    public void Rounding_to_nearest_step()
    {
        var s = new TenantSettings { HrRounding = 5 };
        var l = Hr.ComputeLine(new PayrollLine { Basic = 1000, Fines = 2 }, s);
        Assert.Equal(1000m, l.Net);
        Assert.Equal(2m, l.RoundingAdjust);
    }

    [Fact]
    public void Advance_outstanding_after_recovery()
    {
        var st = new Staff { Name = "Joseph", AdvanceOpening = 500 };
        var exp = new List<Expense>
        {
            new() { HrStaffId = st.Id, HrKind = "advance", Amount = 1000 },
            new() { HrStaffId = st.Id, HrKind = "salary", Amount = 2500, AdvanceRecovered = 750 },
        };
        Assert.Equal(750m, Hr.AdvanceOutstanding(st, exp));
    }

    [Fact]
    public void Gratuity_21_days_a_year_first_five_years()
    {
        var st = new Staff { Basic = 3000, JoiningDate = new DateOnly(2020, 1, 1) };
        var g = Hr.Gratuity(st, [], new DateOnly(2022, 12, 31));
        Assert.True(g.Eligible);
        Assert.Equal(6305.75m, g.Amount);
    }

    [Fact]
    public void Gratuity_capped_at_two_years_basic()
    {
        var st = new Staff { Basic = 1000, JoiningDate = new DateOnly(1990, 1, 1) };
        Assert.Equal(24000m, Hr.Gratuity(st, [], new DateOnly(2026, 1, 1)).Amount);
    }

    [Fact]
    public void Less_than_a_year_no_gratuity()
    {
        var st = new Staff { Basic = 1000, JoiningDate = new DateOnly(2026, 6, 1) };
        Assert.False(Hr.Gratuity(st, [], new DateOnly(2026, 12, 1)).Eligible);
    }
}

public class StatementImportTests
{
    [Fact]
    public void Three_columns_with_trailing_comma_keep_the_sign()
    {
        var rows = MoneyEndpoints.ParseStatement("Date,Description,Amount\n2026-12-01,Card payment,-250.00,\n");
        Assert.Single(rows);
        Assert.Equal(-250m, rows[0].Amount);
    }

    [Fact]
    public void Debit_credit_columns_and_quotes()
    {
        var rows = MoneyEndpoints.ParseStatement("01/12/2026,\"Rent, December\",6000,0\n02/12/2026\tDeposit\t\t1,500.00");
        Assert.Equal(2, rows.Count);
        Assert.Equal("Rent, December", rows[0].Description);
        Assert.Equal(-6000m, rows[0].Amount);
        Assert.Equal(1500m, rows[1].Amount);
    }
}

public class FileSniffTests
{
    [Fact]
    public void Recognises_allowed_types_by_their_first_bytes()
    {
        Assert.Equal("application/pdf", FileEndpoints.Sniff("%PDF-1.7\n"u8.ToArray()));
        Assert.Equal("image/jpeg", FileEndpoints.Sniff([0xFF, 0xD8, 0xFF, 0xE0, 0, 0]));
        Assert.Equal("image/png", FileEndpoints.Sniff([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]));
        Assert.Equal("image/webp", FileEndpoints.Sniff("RIFF\0\0\0\0WEBPVP8 "u8.ToArray()));
    }

    [Fact]
    public void Refuses_anything_else_even_with_a_pdf_name()
    {
        Assert.Null(FileEndpoints.Sniff("<html><script>alert(1)</script>"u8.ToArray()));
        Assert.Null(FileEndpoints.Sniff("MZ\x90\0"u8.ToArray()));   // .exe
        Assert.Null(FileEndpoints.Sniff([]));
    }
}
