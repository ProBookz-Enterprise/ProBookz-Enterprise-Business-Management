using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Features;
using ProBookz.Application;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using Record = ProBookz.Domain.Entities.Record;

namespace ProBookz.Tests;

/// <summary>P04 without a database.</summary>
public class SalesRulesTests
{
    [Fact]
    public void Credit_has_a_state_for_every_side_of_the_limit()
    {
        var c = new Customer { Name = "Customer", CreditLimit = 1000, CreditMode = "block" };
        var s = new TenantSettings();
        CreditStatus At(decimal extra) => new Ledger(new LedgerSnapshot { Customers = [c], Settings = s }, new DateOnly(2026, 12, 31)).CreditStatus(c.Id, extra);
        Assert.Equal(["ok", "ok", "limit", "blocked"], new[] { 100m, 999m, 1000m, 1000.01m }.Select(x => At(x).State));
        s.CreditWarnPercent = 80;
        Assert.Equal(["ok", "near", "near", "limit"], new[] { 799.99m, 800m, 999.99m, 1000m }.Select(x => At(x).State));
        Assert.Equal((1000.01m, 1000m, true), (At(1000.01m).After, At(1000.01m).Limit!.Value, At(1000.01m).Block));
        c.CreditMode = "warn";
        Assert.Equal(("over", false), (At(1001).State, At(1001).Block));
        c.OnHold = true;
        Assert.Equal(("hold", true), (At(1).State, At(1).Block));
        (c.OnHold, c.CreditLimit) = (false, null);
        Assert.Equal("none", At(1_000_000).State);
    }

    [Fact]
    public void An_approval_covers_the_money_and_not_the_work()
    {
        var old = new Record { Status = RecordStatus.CfoApproved, Amount = 10, WorkStatus = WorkStatus.Pending };
        var now = old.Copy();
        (now.WorkStatus, now.CompletedOn, now.DueDate, now.ExpiryDate, now.BeneficiaryId) = (WorkStatus.Completed, new(2026, 1, 1), new(2026, 1, 1), new(2026, 1, 1), Guid.NewGuid());
        Assert.False(ApprovalRules.Breaks(old, now));
        now.AgentFee = 1; now.CustomerId = Guid.NewGuid();
        Assert.Equal(["customer", "agent fee"], ApprovalRules.Changed(old, now));
        Assert.True(ApprovalRules.Breaks(old, now));
        old.Status = now.Status = RecordStatus.Pending;
        Assert.False(ApprovalRules.Breaks(old, now));
    }

    [Theory]
    [InlineData(100, 0, 5, 200, 0, 10)]      // today's rate
    [InlineData(100, 10, 4.5, 100, 30, 3.5)] // the discount counts
    [InlineData(100, 0, 10, 50, 0, 5)]       // saved with 10%, today is 5%: keeps its own rate
    [InlineData(100, 0, 0, 200, 0, 0)]       // no VAT stays no VAT
    [InlineData(100, 0, 4.99, 100, 0, 4.99)] // nothing changed
    public void Vat_follows_a_corrected_amount(decimal charge, decimal discount, decimal vat, decimal newCharge, decimal newDiscount, decimal expected) =>
        Assert.Equal(expected, SalesEndpoints.VatAfterEdit(new Record { ServiceCharge = charge, CusDiscount = discount, VatAmount = vat }, new Record { ServiceCharge = newCharge, CusDiscount = newDiscount }, 5));

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+971", "'+971")]
    [InlineData("-5", "-5")]
    [InlineData("-cmd", "'-cmd")]
    [InlineData("@x, \"y\"", "\"'@x, \"\"y\"\"\"")]
    public void A_csv_cell_never_starts_a_formula(string text, string cell) => Assert.Equal(cell, Api.Common.Csv.Cell(text));
}

/// <summary>P04 on a real PostgreSQL: every route of daily sales work, approvals, credit, bulk entry and quotations. Made-up data only.</summary>
[Collection("app")]
public class SalesControlTests(AppFixture app)
{
    private static readonly string Today = LedgerLoader.DubaiNow().ToString("yyyy-MM-dd");
    private static string Day(int days) => LedgerLoader.DubaiNow().AddDays(days).ToString("yyyy-MM-dd");
    private static decimal Num(JsonElement e, string k) => e.GetProperty(k).GetDecimal();
    private static string Str(JsonElement e, string k) => e.GetProperty(k).ToString();
    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();
    private static uint Version(JsonElement e) => e.GetProperty("rowVersion").GetUInt32();

    private static object Row(Guid? customer, decimal charge = 100, decimal amount = 0, string service = "Typing", string app = "", decimal discount = 0, Guid? book = null, Guid? agent = null, decimal commission = 0, decimal fee = 0,
        bool vat = false, Guid? employee = null, bool repeat = false, string? date = null) =>
        new { date = date ?? Today, customerId = customer, application = service, applicationNo = app, amount, cashBookId = book, agentId = agent, cusDiscount = discount, serviceCharge = charge, agentCommission = commission, agentFee = fee, vat, beneficiaryId = employee, repeat };
    private static object Doc(Guid customer, decimal gov = 0, decimal service = 100, decimal discount = 0, bool vat = false, string kind = "invoice", Guid? line = null, string? creditReason = null, string? reason = null, Guid? employee = null, string description = "Service") =>
        new { kind, date = Today, customerId = customer, vatApplicable = vat, creditReason, reason, lines = new[] { new { id = line, description, qty = 1, govFee = gov, serviceFee = service, discount, beneficiaryId = employee } } };
    private static object Quick(Guid customer, decimal charge = 100, decimal amount = 0, string service = "Quick", decimal discount = 0, Guid? book = null, Guid? agent = null, decimal commission = 0, decimal fee = 0, bool vat = false, Guid? employee = null, string? creditReason = null) =>
        new { date = Today, customerId = customer, application = service, amount, serviceCharge = charge, cusDiscount = discount, vatApplicable = vat, vatInclusive = false, byAgent = agent != null, agentId = agent, cashBookId = book, agentCommission = commission, agentFee = fee, completeNow = true, paid = 0, beneficiaryId = employee, creditReason };

    private static async Task<JsonElement> Refused(Client c, string method, string path, object? body, string because, int status = 400)
    {
        var (s, b) = await c.Call(method, path, body);
        Assert.True(s == status && b.TryGetProperty("error", out var e) && e.GetString()!.Contains(because), $"{method} {path} answered {s}: {b}");
        return b;
    }
    private static async Task Set(Client c, params (string Key, JsonNode? Value)[] changes)
    {
        var s = JsonNode.Parse((await c.Ok("GET", "/settings")).GetRawText())!;
        foreach (var (k, v) in changes) s[k] = v;
        await c.Ok("PUT", "/settings", s);
    }
    private static async Task<JsonElement[]> Records(Client c, string filter = "") => (await c.Ok("GET", "/records" + filter)).EnumerateArray().ToArray();
    private static async Task<decimal> Owes(Client c, Guid customer) => Num(await c.Ok("GET", $"/reports/customers/{customer}/statement"), "balance");
    private static object Pick(IEnumerable<JsonElement> rows) => rows.Select(r => new { id = Id(r), version = Version(r) }).ToArray();
    private static object Review(string step, IEnumerable<JsonElement> rows, string? reason = null) => new { step, rows = Pick(rows), reason };
    private async Task<long> Audits(Client c, string action, Guid? entity = null) =>
        (long)(await AppFixture.Sql(app.AdminDb, $"SELECT count(*) FROM audit_logs WHERE tenant_id = '{c.TenantId}' AND action = '{action}'" + (entity is { } e ? $" AND entity_id = '{e}'" : "")))!;

    // ---------- W01: every route ----------

    [DbFact]
    public async Task The_same_job_posts_the_same_on_every_route()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var bank = await c.Create("/cash-books", new { name = "Bank", type = "debit" });
        var card = await c.Create("/cash-books", new { name = "Agent card", type = "debit", isServiceAgentCard = true });
        var agent = await c.Create("/agents", new { name = "Agent", commissionSettlement = "deducted" });
        async Task Work(Guid invoice, Guid book)
        {
            var line = Id((await c.Ok("GET", "/invoices/" + invoice)).GetProperty("records")[0]);
            await c.Ok("POST", "/work-items/" + line, new { agentId = agent, cashBookId = book, agentCommission = 30, agentFee = 5, action = "complete" });
        }
        foreach (var book in new[] { bank, card })
        {
            await c.Ok("POST", "/bulk-entry", new[] { Row(customer, 100, 1000, "Bulk", discount: 10, book: book, agent: agent, commission: 30, fee: 5, vat: true) });
            await c.Ok("POST", "/bulk-entry/save", new { rows = new[] { Row(customer, 100, 1000, "Import", discount: 10, book: book, agent: agent, commission: 30, fee: 5, vat: true) }, name = "x.csv", original = "a,b" });
            await c.Ok("POST", "/quick-entry", Quick(customer, 100, 1000, discount: 10, book: book, agent: agent, commission: 30, fee: 5, vat: true));
            await Work(await c.Create("/invoices", Doc(customer, 1000, 100, 10, vat: true)), book);
            var quote = await c.Create("/invoices", Doc(customer, 1000, 100, 10, vat: true, kind: "quotation"));
            await Work(Id(await c.Ok("POST", $"/invoices/{quote}/convert")), book);
            var ids = (await Records(c)).Where(r => r.GetProperty("cashBookId").GetGuid() == book).Select(Id).ToHashSet();
            var effects = (await c.Ok("GET", "/reports/finance-check")).GetProperty("entries").EnumerateArray().Where(e => ids.Contains(Id(e))).Select(e => Str(e, "effect")).ToList();
            Assert.Equal(5, effects.Count);
            Assert.Single(effects.Distinct());
        }

        // a package: quick entry adds its steps, the same as an invoice with these lines
        await c.Ok("POST", "/packages", new { name = "New visa", steps = new[] { new { description = "Entry permit", govFee = 300, serviceCharge = 50 }, new { description = "Medical", govFee = 200, serviceCharge = 40 } } });
        var before = await Owes(c, customer);
        var inv = await c.Ok("POST", "/quick-entry", Quick(customer, service: "New visa"));
        Assert.Equal((2, 590m), (inv.GetProperty("lines").GetArrayLength(), await Owes(c, customer) - before));
        var note = await c.Ok("POST", "/bulk-entry/preview", new { rows = new[] { Row(customer, service: "New visa") } });
        Assert.Contains("name of a package", Str(note.GetProperty("rows")[0], "warnings"));
    }

    [DbFact]
    public async Task The_employee_is_kept_on_every_route()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var other = await c.Create("/customers", new { name = "Other" });
        var company = await c.Create("/companies", new { name = "Company", customerId = customer });
        var ana = await c.Create("/company-employees", new { name = "Ana", companyId = company });
        var ben = await c.Create("/company-employees", new { name = "Ben", companyId = company });
        await c.Ok("POST", "/bulk-entry", new[] { Row(customer, employee: ana) });
        await c.Ok("POST", "/quick-entry", Quick(customer, employee: ana));
        var quote = await c.Create("/invoices", Doc(customer, kind: "quotation", employee: ana));
        var inv = Id(await c.Ok("POST", $"/invoices/{quote}/convert"));
        Assert.All(await Records(c), r => Assert.Equal(ana, r.GetProperty("beneficiaryId").GetGuid()));
        Assert.Equal(3, (await Records(c)).Length);
        foreach (var (path, body) in new (string, object)[] { ("/bulk-entry", new[] { Row(other, employee: ana) }), ("/quick-entry", Quick(other, employee: ana)), ("/invoices", Doc(other, employee: ana)) })
            await Refused(c, "POST", path, body, "belongs to another customer");

        // set on the entry: the invoice line follows, so editing the invoice does not bring the old person back
        var page = await c.Ok("GET", "/invoices/" + inv);
        Assert.Equal("Ana", page.GetProperty("people").GetProperty(ana.ToString()).GetString());
        await c.Ok("PUT", $"/records/{Id(page.GetProperty("records")[0])}/people", new { beneficiaryId = ben });
        Assert.Equal(ben, (await c.Ok("GET", "/invoices/" + inv)).GetProperty("invoice").GetProperty("lines")[0].GetProperty("beneficiaryId").GetGuid());
    }

    [DbFact]
    public async Task Numbers_are_unique_when_many_save_at_the_same_moment()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => (i % 3) switch
        {
            0 => c.Ok("POST", "/invoices", Doc(customer)), 1 => c.Ok("POST", "/invoices", Doc(customer, kind: "quotation")),
            _ => c.Ok("POST", "/bulk-entry/save", new { rows = new[] { Row(customer, app: "A" + i), Row(customer, app: "B" + i) } }),
        }));
        string[] Series(IEnumerable<JsonElement> rows, string k) => rows.Select(r => Str(r, k)).Order().ToArray();
        string[] Expect(string prefix, int n) => Enumerable.Range(1, n).Select(i => $"{prefix}-{i:D5}").ToArray();
        Assert.Equal(Expect("INV", 10), Series((await c.Ok("GET", "/invoices")).EnumerateArray(), "no"));
        Assert.Equal(Expect("QUO", 10), Series((await c.Ok("GET", "/invoices?kind=quotation")).EnumerateArray(), "no"));
        Assert.Equal(Expect("BILL", 20), Series(await Records(c, "?kind=entry"), "txnNo"));
        Assert.Equal(Expect("BAT", 10), Series((await c.Ok("GET", "/bulk-entry/batches")).EnumerateArray(), "no"));
    }

    // ---------- W02, W06: approvals ----------

    [DbFact]
    public async Task A_decision_counts_for_exactly_the_rows_that_were_seen()
    {
        var owner = await app.Business();
        await Set(owner, ("approvals", true));
        var manager = await app.Member(owner, "manager"); var staff = await app.Member(owner, "staff");
        var customer = await owner.Create("/customers", new { name = "Customer" });
        await owner.Ok("POST", "/bulk-entry", Enumerable.Range(1, 5).Select(i => Row(customer, i * 100, app: "N" + i)).ToArray());
        var seen = (await Records(owner)).OrderBy(r => Num(r, "serviceCharge")).ToArray();
        async Task<string> States() => string.Join(" ", (await Records(owner)).OrderBy(r => Num(r, "serviceCharge")).Select(r => Str(r, "status")[..3]));

        Assert.Equal(403, await staff.Status("POST", "/records/review", Review("manager", seen)));
        await Refused(manager, "POST", "/records/review", new { step = "manager", rows = new[] { new { id = Id(seen[0]) } } }, "which version");
        await Refused(owner, "POST", "/records/review", Review("final", seen[..1]), "needs the first approval"); // no step can be skipped
        // one of the rows was changed after the person saw it: nothing at all is approved
        await owner.Ok("PUT", "/records/" + Id(seen[1]), new { date = Today, customerId = customer, application = "Typing", amount = 0, serviceCharge = 250, cusDiscount = 0, agentCommission = 0, agentFee = 0 });
        await Refused(manager, "POST", "/records/review", Review("manager", seen[..3]), "Someone else changed", 409);
        Assert.Equal("pen pen pen pen pen", await States());

        seen = (await Records(owner)).OrderBy(r => Num(r, "serviceCharge")).ToArray();
        Assert.Equal(3, (await manager.Ok("POST", "/records/review", Review("manager", seen[..3]))).GetProperty("decided").GetInt32());
        Assert.Equal("man man man pen pen", await States()); // the others are untouched
        foreach (var r in seen[..3]) Assert.Equal(1, await Audits(owner, "approved", Id(r)));
        await Refused(manager, "POST", "/records/review", Review("manager", seen[..3]), "Someone else changed", 409); // a second time with the old list
        seen = (await Records(owner)).OrderBy(r => Num(r, "serviceCharge")).ToArray();
        await Refused(manager, "POST", "/records/review", Review("final", seen[..2]), "needs the owner or CFO");
        await owner.Ok("POST", "/records/review", Review("final", seen[..2]));
        Assert.Equal("cfo cfo man pen pen", await States());

        // what can still be chosen, with the filters of the page
        async Task<int> Can(string step, string filter = "") => (await owner.Ok("GET", $"/records/review-set?step={step}{filter}")).GetProperty("total").GetInt32();
        Assert.Equal((2, 1, 5, 3, 1), (await Can("manager"), await Can("final"), await Can("reject"), await Can("reopen"), await Can("manager", "&q=N5")));

        // rejecting and reopening need a reason; the history of one entry shows everything
        seen = (await Records(owner)).OrderBy(r => Num(r, "serviceCharge")).ToArray();
        await Refused(owner, "POST", "/records/review", Review("reopen", seen[..1]), "Enter a reason");
        await Refused(owner, "POST", "/records/review", Review("reject", seen[..1], " "), "Enter a reason");
        await Refused(manager, "POST", "/records/review", Review("reject", seen[..1], "Not ours"), "Only the owner or CFO");
        await owner.Ok("POST", "/records/review", Review("reopen", seen[..2], "Wrong price"));
        Assert.Equal("pen pen man pen pen", await States());
        var history = (await manager.Ok("GET", $"/records/{Id(seen[0])}/history")).EnumerateArray().Select(h => Str(h, "action")).ToArray();
        Assert.Equal(["reopened", "approved_final", "approved"], history.Where(a => a is not ("added" or "modified")));
        Assert.Contains("Wrong price", (await manager.Ok("GET", $"/records/{Id(seen[0])}/history")).ToString());
        Assert.Equal(403, await staff.Status("GET", $"/records/{Id(seen[0])}/history"));
        await Refused(owner, "DELETE", "/records/" + Id(seen[3]), await owner.Seen("/records/" + Id(seen[3])), "Enter a reason");
        Assert.Equal(204, await owner.Status("DELETE", "/records/" + Id(seen[3]), await owner.Seen("/records/" + Id(seen[3]), new { reason = "Entered twice" })));
        Assert.Equal(1, await Audits(owner, "deleted_because", Id(seen[3])));
    }

    [DbFact]
    public async Task Two_people_and_the_report_gate()
    {
        var owner = await app.Business();
        await Set(owner, ("approvals", true), ("hideUnapproved", true), ("twoPeople", true));
        var cfo = await app.Member(owner, "cfo"); var manager = await app.Member(owner, "manager");
        await Refused(manager, "PUT", "/settings", With(await manager.Ok("GET", "/settings"), "twoPeople", false), "Only the owner or CFO");
        var customer = await owner.Create("/customers", new { name = "Customer" });
        await owner.Ok("POST", "/bulk-entry", new[] { Row(customer, 100) });
        async Task<decimal> Income() => Num((await owner.Ok("GET", $"/reports/profit-loss?from={Today}&to={Today}")), "profit");
        var path = "/records/" + Id((await Records(owner)).Single());
        Assert.Equal(0, await Income());
        await owner.Ok("POST", path + "/approve", await owner.Seen(path + "/approve"));
        await Refused(owner, "POST", path + "/approve", await owner.Seen(path + "/approve"), "another person must give the final one");
        Assert.Equal(0, await Income()); // the first approval alone does not open the gate
        await cfo.Ok("POST", path + "/approve", await cfo.Seen(path + "/approve"));
        Assert.Equal(100, await Income());
        await cfo.Ok("POST", path + "/reopen", await cfo.Seen(path + "/reopen", new { reason = "Wrong price" }));
        Assert.Equal(0, await Income());

        static JsonNode With(JsonElement e, string key, JsonNode? value) { var n = JsonNode.Parse(e.GetRawText())!; n[key] = value; return n; }
    }

    [DbFact]
    public async Task An_approved_invoice_is_locked_and_keeps_its_earlier_versions()
    {
        var owner = await app.Business();
        await Set(owner, ("approvals", true));
        var manager = await app.Member(owner, "manager");
        var customer = await owner.Create("/customers", new { name = "Customer" });
        var inv = await owner.Create("/invoices", Doc(customer, 0, 100, vat: true));
        async Task<JsonElement> Page() => await owner.Ok("GET", "/invoices/" + inv);
        var line = Id((await Page()).GetProperty("invoice").GetProperty("lines")[0]);
        async Task Step(string step, string? reason = null) => await owner.Ok("POST", "/records/review", Review(step, (await Page()).GetProperty("records").EnumerateArray(), reason));
        await Step("manager");
        await manager.Ok("PUT", "/invoices/" + inv, Doc(customer, 0, 100, vat: true, line: line)); // nothing that was approved changes
        Assert.Equal("manager_approved", Str((await Page()).GetProperty("records")[0], "status"));
        await manager.Ok("PUT", "/invoices/" + inv, Doc(customer, 0, 150, vat: true, line: line, reason: "New price"));
        Assert.Equal("pending", Str((await Page()).GetProperty("records")[0], "status"));
        Assert.Equal(1, await Audits(owner, "approval_cancelled"));
        await Step("manager"); await Step("final");
        await Refused(owner, "PUT", "/invoices/" + inv, Doc(customer, 0, 170, vat: true, line: line), "is locked");
        await Refused(manager, "POST", $"/invoices/{inv}/void", await manager.Seen($"/invoices/{inv}/void", new { reason = "Wrong customer" }), "Only the owner or CFO");
        await Step("reopen", "New price again");
        await owner.Ok("PUT", "/invoices/" + inv, Doc(customer, 0, 170, vat: true, line: line, reason: "Price agreed by phone"));

        var versions = (await Page()).GetProperty("versions").EnumerateArray().ToArray();
        Assert.Equal(["2 Price agreed by phone", "1 New price", "0 "], versions.Select(v => $"{Str(v, "revision")} {Str(v, "reason")}"));
        var first = (await owner.Ok("GET", $"/invoices/{inv}/versions/{Id(versions[2])}")).GetProperty("document");
        Assert.Equal((105m, 100m), (Num(first, "total"), Num(first.GetProperty("lines")[0], "serviceFee")));
        foreach (var sql in new[] { "UPDATE invoice_versions SET reason = 'x'", "DELETE FROM invoice_versions", "DELETE FROM entry_batches" })
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => AppFixture.Sql(app.AdminDb, sql));

        // a rejected line stays on the document and says so; it is not charged (GAP-079)
        await owner.Ok("POST", $"/records/{Id((await Page()).GetProperty("records")[0])}/reject", new { reason = "Not done", version = Version((await Page()).GetProperty("records")[0]) });
        var page = await Page();
        Assert.Equal((line, "Not done"), (page.GetProperty("rejectedLines")[0].GetProperty("lineId").GetGuid(), Str(page.GetProperty("rejectedLines")[0], "reason")));
        Assert.Equal((178.5m, 0m), (Num(page.GetProperty("invoice"), "total"), Num(page.GetProperty("state"), "total")));
        await Refused(owner, "POST", $"/invoices/{inv}/void", await owner.Seen($"/invoices/{inv}/void"), "Enter a reason");
        Assert.Equal(204, await owner.Status("POST", $"/invoices/{inv}/void", await owner.Seen($"/invoices/{inv}/void", new { reason = "Wrong customer" })));
        Assert.Equal("Wrong customer", Str((await Page()).GetProperty("invoice"), "statusReason"));
    }

    [DbFact]
    public async Task The_data_pool_pages_totals_and_exports_the_same_rows()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "=Formula, LLC" });
        await c.Ok("POST", "/bulk-entry", Enumerable.Range(1, 130).Select(i => Row(customer, i, app: "P" + i, date: Day(-i))).ToArray());
        const string all = "from=0001-01-01&to=9999-12-31";
        var one = await c.Ok("GET", "/records/page?" + all);
        var two = await c.Ok("GET", $"/records/page?{all}&page=2");
        Assert.Equal((100, 30, 130, 2, 130m * 131 / 2), (one.GetProperty("rows").GetArrayLength(), two.GetProperty("rows").GetArrayLength(), one.GetProperty("total").GetInt32(), two.GetProperty("page").GetInt32(), Num(two.GetProperty("totals"), "serviceCharge")));
        var dates = one.GetProperty("rows").EnumerateArray().Concat(two.GetProperty("rows").EnumerateArray()).Select(r => Str(r, "date")).ToArray();
        Assert.Equal(dates.OrderDescending(), dates);
        Assert.Equal(130, dates.Distinct().Count());
        await c.Ok("POST", $"/records/{Id(one.GetProperty("rows")[0])}/reject", new { reason = "Entered twice", version = Version(one.GetProperty("rows")[0]) });
        var again = await c.Ok("GET", "/records/page?" + all);
        Assert.Equal((130, 1, 130m * 131 / 2 - 1), (again.GetProperty("total").GetInt32(), again.GetProperty("rejected").GetInt32(), Num(again.GetProperty("totals"), "serviceCharge")));
        var csv = (await c.Text("/records/export?" + all)).Trim().Split('\n');
        Assert.Equal(131, csv.Length);
        Assert.Contains("\"'=Formula, LLC\"", csv[1]);
        // the day of the job and the moment of typing are two things
        Assert.All(one.GetProperty("rows").EnumerateArray(), r => Assert.NotEqual(Str(r, "date"), Str(r, "submitDate")[..10]));
    }

    // ---------- W03: credit ----------

    [DbFact]
    public async Task A_block_can_be_passed_only_with_a_role_and_a_reason()
    {
        var owner = await app.Business();
        var manager = await app.Member(owner, "manager"); var staff = await app.Member(owner, "staff");
        var customer = await owner.Create("/customers", new { name = "Customer", creditLimit = 100, creditMode = "block" });
        const string why = "Director agreed by phone";
        await staff.Ok("POST", "/invoices", Doc(customer, 0, 100)); // exactly the limit is allowed
        Assert.Equal(("limit", "blocked"), (Str(await staff.Ok("GET", $"/customers/{customer}/credit"), "state"), Str(await staff.Ok("GET", $"/customers/{customer}/credit?extra=0.01"), "state")));

        Assert.Equal("credit_block", Str(await Refused(staff, "POST", "/invoices", Doc(customer, 0, 10), "over the credit limit"), "code"));
        await Refused(staff, "POST", "/invoices", Doc(customer, 0, 10, creditReason: why), "Only a manager");
        await Refused(manager, "POST", "/invoices", Doc(customer, 0, 10, creditReason: "ok"), "at least 10 letters");
        Assert.Equal(0, await Audits(owner, "credit_override"));
        await manager.Ok("POST", "/invoices", Doc(customer, 0, 10, creditReason: why));
        Assert.Equal(1, await Audits(owner, "credit_override", customer));

        // the same on the other routes
        await Refused(manager, "POST", "/quick-entry", Quick(customer, 10), "over the credit limit");
        await manager.Ok("POST", "/quick-entry", Quick(customer, 10, creditReason: why));
        object bulk(string? reason) => new { rows = new[] { Row(customer, 10) }, creditReason = reason };
        await Refused(manager, "POST", "/bulk-entry/save", bulk(null), "over the credit limit");
        await manager.Ok("POST", "/bulk-entry/save", bulk(why));
        var quote = await manager.Create("/invoices", Doc(customer, 0, 10, kind: "quotation")); // a quotation is not a debt
        await Refused(manager, "POST", $"/invoices/{quote}/convert", null, "over the credit limit");
        await manager.Ok("POST", $"/invoices/{quote}/convert", new { creditReason = why });
        var row = (await Records(owner, "?kind=entry")).Single();
        object edit(string? reason) => new { date = Today, customerId = customer, application = "Typing", amount = 0, serviceCharge = 20, cusDiscount = 0, agentCommission = 0, agentFee = 0, creditReason = reason };
        await Refused(manager, "PUT", "/records/" + Id(row), edit(null), "over the credit limit");
        await manager.Ok("PUT", "/records/" + Id(row), edit(why));
        await owner.Ok("POST", $"/records/{Id(row)}/reject", await owner.Seen($"/records/{Id(row)}/reject", new { reason = "Entered twice" }));
        await Refused(manager, "POST", $"/records/{Id(row)}/restore", await manager.Seen($"/records/{Id(row)}/restore"), "over the credit limit");
        await manager.Ok("POST", $"/records/{Id(row)}/restore", await manager.Seen($"/records/{Id(row)}/restore", new { creditReason = why }));
        Assert.Equal(6, await Audits(owner, "credit_override", customer));
        Assert.Equal(150, await Owes(owner, customer));

        // a hold stops also managers; a limit that only warns saves and leaves a trace
        await owner.Ok("PUT", "/customers/" + customer, new { name = "Customer", onHold = true, holdReason = "Cheque returned" });
        Assert.Equal("credit_hold", Str(await Refused(manager, "POST", "/quick-entry", Quick(customer, 1, creditReason: why), "Only the owner or CFO"), "code"));
        await owner.Ok("POST", "/quick-entry", Quick(customer, 1, creditReason: why));
        await owner.Ok("PUT", "/customers/" + customer, new { name = "Customer", creditLimit = 100, creditMode = "warn" });
        await staff.Ok("POST", "/quick-entry", Quick(customer, 1));
        Assert.Equal(1, await Audits(owner, "credit_warning", customer));
    }

    // ---------- W05: bulk entry ----------

    [DbFact]
    public async Task Two_hundred_rows_lose_nothing_and_post_nothing_twice()
    {
        var c = await app.Business();
        var customers = new List<Guid>();
        for (var i = 0; i < 4; i++) customers.Add(await c.Create("/customers", new { name = "Customer " + i }));
        // 170 good rows, 10 without a customer, 10 with a negative fee, 5 that repeat a row above, 5 that are already saved
        await c.Ok("POST", "/bulk-entry", Enumerable.Range(1, 5).Select(i => Row(customers[0], 10, app: "SAVED-" + i)).ToArray());
        var rows = Enumerable.Range(1, 170).Select(i => Row(customers[i % 4], i, app: "R" + i)).Concat(Enumerable.Range(1, 10).Select(i => Row(null, i, app: "NC" + i)))
            .Concat(Enumerable.Range(1, 10).Select(i => Row(customers[1], 10, -i, app: "NEG" + i))).Concat(Enumerable.Range(1, 5).Select(i => Row(customers[i % 4], i, app: "R" + i)))
            .Concat(Enumerable.Range(1, 5).Select(i => Row(customers[0], 10, app: "saved-" + i))).ToArray();
        var preview = await c.Ok("POST", "/bulk-entry/preview", new { rows });
        var totals = preview.GetProperty("totals");
        Assert.Equal((200, 170, 20, 10, 170m * 171 / 2), (totals.GetProperty("sent").GetInt32(), totals.GetProperty("good").GetInt32(), totals.GetProperty("errors").GetInt32(), totals.GetProperty("repeats").GetInt32(), Num(totals, "customerTotal")));
        Assert.Equal(5, (await Records(c)).Length); // a preview saves nothing

        await Refused(c, "POST", "/bulk-entry/save", new { rows }, "Row 171: Choose the customer."); // all or nothing, unless asked
        Assert.Equal(5, (await Records(c)).Length);
        var saved = await c.Ok("POST", "/bulk-entry/save", new { rows, onlyGood = true, name = "C:\\files\\jobs.csv", original = "the file" });
        Assert.Equal((170, 200), (saved.GetProperty("saved").GetInt32(), saved.GetProperty("rows").GetArrayLength())); // every row has an answer
        Assert.Equal(["error 20", "repeat 10", "saved 170"], saved.GetProperty("rows").EnumerateArray().GroupBy(r => Str(r, "state")).Select(g => $"{g.Key} {g.Count()}").Order());
        Assert.Equal(175, (await Records(c)).Length);
        // what a file says and nobody could find is an error of that row, never an empty field
        var strange = new { rows = new object[] { new { date = Today, customerId = customers[0], application = "Typing", serviceCharge = 5, unknown = "Agent “Nobody”" }, new { unknown = "Customer “Nobody”" } } };
        var lost = (await c.Ok("POST", "/bulk-entry/preview", strange)).GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["error", "error"], lost.Select(r => Str(r, "state")));
        Assert.Contains("Not found or not clear: Agent “Nobody”.", lost[0].GetProperty("problems").EnumerateArray().Select(p => p.GetString()));
        await Refused(c, "POST", "/bulk-entry/save", strange, "Not found or not clear");
        // sending everything again posts nothing
        await Refused(c, "POST", "/bulk-entry/save", new { rows, onlyGood = true }, "already saved as BILL-");
        Assert.Equal(175, (await Records(c)).Length);

        // correct the refused rows and go on; a repeated row needs a clear yes
        var rest = Enumerable.Range(1, 10).Select(i => Row(customers[2], i, app: "NC" + i)).Append(Row(customers[1], 1, app: "R1", repeat: true)).ToArray();
        Assert.Equal(11, (await c.Ok("POST", "/bulk-entry/save", new { rows = rest })).GetProperty("saved").GetInt32());
        Assert.Equal(186, (await Records(c)).Length);

        // the archive hides the batch and touches no money; there is no delete
        var batch = (await c.Ok("GET", "/bulk-entry/batches")).EnumerateArray().Single(b => Str(b, "name") != "");
        var path = "/bulk-entry/batches/" + Id(batch);
        Assert.Equal(("jobs.csv", 200, 170), (Str(batch, "name"), batch.GetProperty("received").GetInt32(), batch.GetProperty("saved").GetInt32()));
        Assert.Equal("the file", await c.Text(path + "/file?what=original"));
        Assert.Equal(201, (await c.Text(path + "/file")).Trim().Split('\n').Length);
        var owed = await Owes(c, customers[3]);
        Assert.Equal(405, await c.Status("DELETE", path));
        await Refused(c, "POST", path + "/archive", new { archive = true }, "Enter a reason");
        Assert.Equal(204, await c.Status("POST", path + "/archive", new { archive = true, reason = "Month closed" }));
        Assert.Equal((owed, 186), (await Owes(c, customers[3]), (await Records(c)).Length));
        Assert.Equal(1, (await c.Ok("GET", "/bulk-entry/batches?archived=true")).GetArrayLength());

        // taking the money back is a decision on the entries, with a reason
        var set = await c.Ok("GET", $"/records/review-set?step=reject&batch={Id(batch)}");
        Assert.Equal(170, set.GetProperty("total").GetInt32());
        await c.Ok("POST", "/records/review", Review("reject", set.GetProperty("rows").EnumerateArray(), "Wrong file"));
        var entries = (await c.Ok("GET", path)).GetProperty("entries");
        Assert.Equal((0, 170), (entries.GetProperty("counted").GetInt32(), entries.GetProperty("rejected").GetInt32()));
    }

    [DbFact]
    public async Task No_row_disappears_silently()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer", creditLimit = 150, creditMode = "block" });
        var free = await c.Create("/customers", new { name = "Free" });
        // a row that has only an agent fee was skipped without a word before P04
        var fee = await c.Ok("POST", "/bulk-entry/save", new { rows = new[] { Row(free, 0, service: "", fee: 3625) } });
        Assert.Contains("no agent", Str(fee.GetProperty("rows")[0], "warnings"));
        Assert.Equal(3625, Num((await Records(c)).Single(), "agentFee"));
        await Refused(c, "POST", "/bulk-entry", """[{"date":"2026-12-01","customerId":null,"application":"x","serviceCharge":1}]""", "Row 1: Choose the customer.");
        await Refused(c, "POST", "/bulk-entry", """[{"customerId":null,"application":"","serviceCharge":0,"agentFee":2}]""", "Enter the date. Choose the customer.");
        await Refused(c, "POST", "/bulk-entry", new[] { Row(null, 0, service: "") }, "Row 1: Choose the customer."); // only a date: started, so not skipped (P04 review)
        await Refused(c, "POST", "/bulk-entry", "[{},{}]", "Nothing to save");

        // over the limit: all rows of that customer wait, the others are saved
        var r = await c.Ok("POST", "/bulk-entry/save", new { rows = new[] { Row(customer, 100, app: "1"), Row(free, 5), Row(customer, 100, app: "2") }, onlyGood = true });
        Assert.Equal(["error", "saved", "error"], r.GetProperty("rows").EnumerateArray().Select(x => Str(x, "state")));
        Assert.Equal(0, await Owes(c, customer));

        // the same rows from two people at the same moment
        object same = new { rows = new[] { Row(free, 77, app: "X-1"), Row(free, 77, app: "X-2") } };
        var two = await Task.WhenAll(c.Call("POST", "/bulk-entry/save", same), c.Call("POST", "/bulk-entry/save", same));
        Assert.Equal([200, 400], two.Select(x => x.Status).Order());
        Assert.Equal(2, (await Records(c, "?q=X-")).Length);
        Assert.Equal(400, await c.Status("POST", "/bulk-entry/save", new { rows = Enumerable.Range(0, 1001).Select(_ => Row(free)).ToArray() }));
    }

    [DbFact]
    public async Task Bulk_batches_belong_to_one_business()
    {
        var a = await app.Business("A"); var b = await app.Business("B");
        var customer = await a.Create("/customers", new { name = "Customer" });
        var batch = (await a.Ok("POST", "/bulk-entry/save", new { rows = new[] { Row(customer) }, name = "a.csv", original = "x" })).GetProperty("batchId").GetGuid();
        var staff = await app.Member(a, "staff");
        Assert.Equal(200, await staff.Status("GET", "/bulk-entry/batches/" + batch));
        Assert.Equal(403, await staff.Status("POST", $"/bulk-entry/batches/{batch}/archive", new { archive = true, reason = "Not mine" }));
        foreach (var path in new[] { "", "/file", "/file?what=original" }) Assert.Equal(404, await b.Status("GET", $"/bulk-entry/batches/{batch}{path}"));
        Assert.Equal(400, await b.Status("POST", $"/bulk-entry/batches/{batch}/archive", new { archive = true, reason = "Not mine" }));
        await Refused(b, "POST", "/bulk-entry/save", new { rows = new[] { Row(customer) } }, "was not found");
        await using var db = AppFixture.Context(app.AppDb, b.TenantId);
        Assert.Equal(0, await db.EntryBatches.IgnoreQueryFilters().CountAsync() + await db.InvoiceVersions.IgnoreQueryFilters().CountAsync()); // PostgreSQL itself
    }

    // ---------- W07: quotations and work ----------

    [DbFact]
    public async Task A_quotation_never_posts_and_can_be_closed_with_its_history()
    {
        var c = await app.Business();
        var staff = await app.Member(c, "staff");
        var customer = await c.Create("/customers", new { name = "Customer" });
        async Task<string> Books() { var r = await c.Ok("GET", "/reports/finance-check"); return r.GetProperty("accounts") + " " + r.GetProperty("outputVat") + " " + r.GetProperty("income"); }
        var empty = await Books();
        var quote = await staff.Create("/invoices", Doc(customer, 500, 100, 10, vat: true, kind: "quotation"));
        var page = await staff.Ok("GET", "/invoices/" + quote);
        Assert.Equal((500m, 100m, 10m, 4.5m, 594.5m), (Num(page.GetProperty("invoice"), "govSubtotal"), Num(page.GetProperty("invoice"), "serviceSubtotal"), Num(page.GetProperty("invoice"), "discountTotal"), Num(page.GetProperty("invoice"), "vat"), Num(page.GetProperty("invoice"), "total")));
        Assert.Equal((empty, 0, 0), (await Books(), (await Records(c)).Length, (await c.Ok("GET", "/work-items?show=all")).GetArrayLength()));

        var path = "/invoices/" + quote;
        await Refused(staff, "POST", path + "/close", new { reason = "" }, "Enter why");
        await staff.Ok("POST", path + "/close", new { reason = "Too expensive" });
        await Refused(c, "POST", path + "/convert", null, "Only draft quotations");
        await Refused(c, "PUT", path, Doc(customer, kind: "quotation"), "can't be edited");
        await Refused(c, "POST", path + "/close", new { reason = "Again" }, "already converted, closed");
        var closed = (await c.Ok("GET", "/invoices?kind=quotation&status=Closed"))[0];
        Assert.Equal(("QUO-00001", "Too expensive"), (Str(closed, "no"), Str(closed, "statusReason")));
        Assert.Contains("QUO-00001," + Today + ",Customer,594.50,Closed,Too expensive", await c.Text("/invoices/export?kind=quotation"));
        await staff.Ok("POST", path + "/reopen");

        // the customer said yes to the figures on the screen; somebody changed them since
        var old = Version(page.GetProperty("invoice"));
        await Refused(c, "POST", path + "/convert", new { version = old }, "Someone else changed", 409);
        await c.Ok("POST", path + "/convert");
        await Refused(c, "POST", path + "/convert", null, "Only draft quotations");
        Assert.Equal(594.5m, await Owes(c, customer));
        await Refused(c, "POST", $"/invoices/{Id((await c.Ok("GET", "/invoices"))[0])}/close", new { reason = "Lost" }, "Only a quotation");
    }

    [DbFact]
    public async Task Two_lines_finish_alone_and_due_is_not_expiry()
    {
        var c = await app.Business();
        var (one, two) = (await c.Create("/customers", new { name = "One" }), await c.Create("/customers", new { name = "Two" }));
        object line(string name, string? due, string? expiry) => new { description = name, qty = 1, govFee = 0, serviceFee = 100, discount = 0, dueDate = due, expiryDate = expiry };
        var inv = await c.Create("/invoices", new { kind = "invoice", date = Today, customerId = one, vatApplicable = false, lines = new[] { line("Visa", Day(3), Day(20)), line("Licence", Day(-2), Day(200)) } });
        await c.Create("/invoices", new { kind = "invoice", date = Today, customerId = two, vatApplicable = false, lines = new[] { line("Card", null, Day(-1)), line("Typing", null, null) } });
        async Task<string> Work(string filter) => string.Join(" ", (await c.Ok("GET", "/work-items?" + filter)).EnumerateArray().Select(r => Str(r, "application")).Order());
        Assert.Equal("Licence", await Work("show=overdue"));
        Assert.Equal("Visa", await Work("expiry=soon")); // 30 days from the settings
        Assert.Equal("Licence Visa", await Work("expiry=soon&days=365"));
        Assert.Equal(("Card", "Typing", "Licence Visa"), (await Work("expiry=expired"), await Work("expiry=none"), await Work("customer=" + one)));

        var visa = (await c.Ok("GET", "/work-items?q=Visa"))[0];
        await c.Ok("POST", "/work-items/" + Id(visa), new { action = "complete", agentCommission = 0, agentFee = 0 });
        var recs = (await c.Ok("GET", "/invoices/" + inv)).GetProperty("records").EnumerateArray().ToDictionary(r => Str(r, "application"));
        Assert.Equal(("completed", Today, "pending"), (Str(recs["Visa"], "workStatus"), Str(recs["Visa"], "completedOn"), Str(recs["Licence"], "workStatus")));
        Assert.Equal((100m, 0m), (Num(recs["Visa"], "recognizedProfit"), Num(recs["Licence"], "recognizedProfit")));
        Assert.Equal((Day(3), Day(20)), (Str(recs["Visa"], "dueDate"), Str(recs["Visa"], "expiryDate")));
        await c.Ok("POST", "/work-items/" + Id(visa), new { action = "reopen", agentCommission = 0, agentFee = 0 });
        Assert.Equal(0, Num((await c.Ok("GET", "/invoices/" + inv)).GetProperty("records").EnumerateArray().Single(r => Str(r, "application") == "Visa"), "recognizedProfit"));
    }

    [DbFact]
    public async Task With_rules_on_an_invoice_discount_needs_the_rule_or_a_reason()
    {
        var c = await app.Business();
        var staff = await app.Member(c, "staff");
        var customer = await c.Create("/customers", new { name = "Customer" });
        var service = await c.Create("/services", new { name = "Service" });
        var rule = await c.Create("/service-rules", new { kind = "customer", serviceItemId = service, customerId = customer, discount = 10, effectiveFrom = "2026-01-01" });
        await c.Ok("POST", $"/service-rules/{rule}/approve");
        await staff.Ok("POST", "/invoices", Doc(customer, discount: 25)); // rules are off: as before
        await c.Ok("POST", "/service-rules/switch", new { on = true, confirmedBy = "Test Finance", confirmedOn = Today, reference = "Made-up letter for the test" });
        await staff.Ok("POST", "/invoices", Doc(customer, discount: 10));
        await Refused(staff, "POST", "/invoices", Doc(customer, discount: 25), "The rule says discount 10.00, not 25.00");
        var body = JsonNode.Parse(JsonSerializer.Serialize(Doc(customer, discount: 25)))!; body["overrideReason"] = "Special offer this week";
        await Refused(staff, "POST", "/invoices", body, "Ask the owner");
        await c.Ok("POST", "/invoices", body);
        Assert.Equal(1, await Audits(c, "rule_override"));
        // a quotation made before keeps the price that was promised
        await c.Ok("POST", "/service-rules/switch", new { on = false });
        var quote = await c.Create("/invoices", Doc(customer, discount: 40, kind: "quotation"));
        await c.Ok("POST", "/service-rules/switch", new { on = true, confirmedBy = "Test Finance", confirmedOn = Today, reference = "Made-up letter for the test" });
        Assert.Equal(60, Num(await staff.Ok("POST", $"/invoices/{quote}/convert"), "total"));
        // a reason for a quotation is kept too, although a quotation has no entry
        body["kind"] = "quotation";
        await c.Ok("POST", "/invoices", body);
        Assert.Equal(2, await Audits(c, "rule_override"));
    }

    [DbFact]
    public async Task With_rules_on_bulk_entry_checks_the_service_charge_too()
    {
        var c = await app.Business();
        var staff = await app.Member(c, "staff");
        var customer = await c.Create("/customers", new { name = "Customer" });
        var service = await c.Create("/services", new { name = "Visa" });
        var rule = await c.Create("/service-rules", new { kind = "customer", serviceItemId = service, customerId = customer, serviceCharge = 80, effectiveFrom = "2026-01-01" });
        await c.Ok("POST", $"/service-rules/{rule}/approve");
        await c.Ok("POST", "/service-rules/switch", new { on = true, confirmedBy = "Test Finance", confirmedOn = Today, reference = "Made-up letter for the test" });
        object row(decimal charge, string app, string? why = null) => new { date = Today, customerId = customer, application = "Visa", applicationNo = app, amount = 100, serviceCharge = charge, vat = false, overrideReason = why };
        async Task<string> Check(Client who, object r) { var x = (await who.Ok("POST", "/bulk-entry/preview", new { rows = new[] { r } })).GetProperty("rows")[0]; return Str(x, "state") + " " + string.Join(" ", x.GetProperty("problems").EnumerateArray().Select(p => p.GetString())); }
        Assert.Equal("ok ", await Check(staff, row(80, "1")));
        Assert.StartsWith("error The rule says service charge 80.00, not 60.00. Ask the owner", await Check(staff, row(60, "2", "Special price for this customer")));
        Assert.Contains("at least 10 letters", await Check(c, row(60, "2")));
        await Refused(staff, "POST", "/bulk-entry/save", new { rows = new[] { row(80, "1"), row(60, "2") } }, "service charge 80.00");
        Assert.Empty((await c.Ok("GET", "/records")).EnumerateArray());
        await c.Ok("POST", "/bulk-entry/save", new { rows = new[] { row(80, "1"), row(60, "2", "Special price for this customer") } });
        var saved = (await c.Ok("GET", "/records")).EnumerateArray().ToDictionary(r => Str(r, "applicationNo"), r => Str(r, "ruleSnapshot"));
        Assert.DoesNotContain("Special price", saved["1"]);
        Assert.Contains("Special price", saved["2"]);
        // staff see the reason, not which rules were used (GAP-097)
        Assert.DoesNotContain(rule.ToString()!, string.Join(" ", (await staff.Ok("GET", "/records")).EnumerateArray().Select(r => Str(r, "ruleSnapshot"))));
    }

    [DbFact]
    public async Task A_backup_keeps_batches_versions_and_closed_quotations()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        await c.Ok("POST", "/bulk-entry/save", new { rows = new[] { Row(customer, app: "1") }, name = "a.csv", original = "x,y" });
        var inv = await c.Create("/invoices", Doc(customer));
        await c.Ok("PUT", "/invoices/" + inv, Doc(customer, service: 120, reason: "New price"));
        var quote = await c.Create("/invoices", Doc(customer, kind: "quotation"));
        await c.Ok("POST", $"/invoices/{quote}/close", new { reason = "Too expensive" });
        var fresh = await app.Business("Fresh");
        await fresh.Ok("POST", "/data/import", await c.Text("/data/export"));
        await using var db = AppFixture.Context(app.AppDb, fresh.TenantId);
        var batch = await db.EntryBatches.SingleAsync();
        Assert.Equal((batch.Id, "x,y", 1, null), ((await db.Records.SingleAsync(r => r.Kind == "entry")).BatchId!.Value, batch.Original, batch.Rows.Count, batch.SavedBy));
        var version = await db.InvoiceVersions.SingleAsync();
        Assert.Equal((await db.Invoices.SingleAsync(i => i.Kind == "invoice")).Id, version.InvoiceId);
        Assert.Contains("\"total\": 100", version.Snapshot);
        Assert.Equal("Too expensive", (await db.Invoices.SingleAsync(i => i.Status == "closed")).StatusReason);
        Assert.Equal("BAT-00002", Str(await fresh.Ok("POST", "/bulk-entry/save", new { rows = new[] { Row((await db.Customers.SingleAsync()).Id, app: "2") } }), "batchNo"));
    }
}
