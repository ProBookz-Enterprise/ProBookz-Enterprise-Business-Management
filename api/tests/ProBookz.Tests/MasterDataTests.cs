using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace ProBookz.Tests;

/// <summary>P02: parties, archive, protected fields, service rules, opening balances, settings history. Synthetic data only.</summary>
[Collection("app")]
public class MasterDataTests(AppFixture app)
{
    private static readonly string Today = DateTime.UtcNow.AddHours(4).ToString("yyyy-MM-dd");
    private static string Day(int add) => DateTime.UtcNow.AddHours(4).AddDays(add).ToString("yyyy-MM-dd");
    private static string Text(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? "" : e.GetRawText();
    private static JsonObject Edit(JsonElement e, params (string Key, JsonNode? Value)[] set)
    {
        var o = JsonNode.Parse(e.GetRawText())!.AsObject();
        foreach (var (k, v) in set) o[k] = v;
        return o;
    }
    private static object Row(Guid customer, Guid? agent = null, Guid? book = null, decimal amount = 0, decimal charge = 100, decimal discount = 0, decimal commission = 0, decimal fee = 0, string service = "Synthetic service", string? reason = null, string? date = null) => new
    {
        date = date ?? Today, customerId = customer, application = service, amount, cashBookId = book, agentId = agent, cusDiscount = discount, serviceCharge = charge,
        agentCommission = commission, agentFee = fee, vat = false, overrideReason = reason,
    };
    private static object Invoice(Guid customer) => new { kind = "invoice", date = Today, customerId = customer, vatApplicable = true, lines = new[] { new { description = "Line", qty = 1, govFee = 0, serviceFee = 100, discount = 0 } } };
    private static async Task Refused(Client c, string method, string path, object? body, string because)
    {
        var (s, b) = await c.Call(method, path, body);
        Assert.True(s == 400 && Text(b).Contains(because), $"{method} {path} answered {s}: {Text(b)}");
    }
    private static decimal Num(JsonElement e, string k) => e.GetProperty(k).GetDecimal();
    private static async Task<JsonElement> Agent(Client c, Guid id) => (await c.Ok("GET", "/reports/agents")).EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == id);
    private static async Task<decimal> Owes(Client c, Guid id) => Num((await c.Ok("GET", "/reports/customers")).EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == id), "balance");
    private static async Task<decimal> Book(Client c, Guid id) => Num((await c.Ok("GET", "/cash-books/summary")).EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == id), "balance");

    // ---------------- W01, W05: parties ----------------

    [DbFact]
    public async Task Archived_parties_stay_in_history_but_not_in_new_work()
    {
        var o = await app.Business();
        Guid cust = await o.Create("/customers", new { name = "Old customer" }), agent = await o.Create("/agents", new { name = "Old agent" }), book = await o.Create("/cash-books", new { name = "Old bank", type = "debit" });
        var company = await o.Create("/companies", new { name = "Old company", customerId = cust });
        await o.Ok("POST", "/bulk-entry", new[] { Row(cust, agent, commission: 20) });
        var before = await Owes(o, cust);
        await Refused(o, "POST", $"/customers/{cust}/archive", new { archive = true, reason = "" }, "Enter a reason");
        await Refused(o, "DELETE", $"/customers/{cust}", null, "Archive instead");
        foreach (var path in new[] { $"/customers/{cust}", $"/agents/{agent}", $"/cash-books/{book}", $"/companies/{company}" }) await o.Ok("POST", path + "/archive", new { archive = true, reason = "closed" });

        await Refused(o, "POST", "/bulk-entry", new[] { Row(cust) }, "Old customer is archived");
        await Refused(o, "POST", "/invoices", Invoice(cust), "Old customer is archived");
        var active = await o.Create("/customers", new { name = "Active" });
        await Refused(o, "POST", "/bulk-entry", new[] { Row(active, agent) }, "Old agent is archived");
        await Refused(o, "POST", "/bulk-entry", new[] { Row(active, book: book) }, "Old bank is archived");
        await Refused(o, "POST", "/company-employees", new { name = "x", companyId = company }, "Old company is archived");
        await Refused(o, "PUT", $"/customers/{cust}", new { name = "Changed" }, "Restore it");

        // the history and the balance stay, and the debt can still be collected
        Assert.Equal(before, await Owes(o, cust));
        Assert.Contains("Old customer", Text(await o.Ok("GET", $"/reports/customers/{cust}/statement")));
        var cash = (await o.Ok("GET", "/cash-books")).EnumerateArray().Single(b => b.GetProperty("name").GetString() == "Cash").GetProperty("id").GetGuid();
        await o.Ok("POST", "/payments", new { fromType = "customer", fromId = cust, toType = "cashBook", toId = cash, amount = before, date = Today });
        await Refused(o, "POST", "/payments", new { fromType = "customer", fromId = active, toType = "cashBook", toId = book, amount = 5, date = Today }, "Old bank is archived");
        Assert.Equal(0, await Owes(o, cust));
        var rec = (await o.Ok("GET", "/records")).EnumerateArray().First(r => r.GetProperty("customerId").GetGuid() == cust);
        await o.Ok("PUT", $"/records/{rec.GetProperty("id").GetGuid()}", Edit(rec, ("applicationNo", "A-1"))); // an old entry can still be corrected
        // a cash book with money in it can't be archived
        await Refused(o, "POST", $"/cash-books/{cash}/archive", new { archive = true, reason = "closed" }, "still has a balance");
        await o.Ok("POST", $"/customers/{cust}/archive", new { archive = false });
        await o.Ok("POST", "/bulk-entry", new[] { Row(cust) });
        Assert.Contains("ArchivedAt", Text(await o.Ok("GET", "/team/audit?take=300")));
        // staff: Left instead of archive
        var person = await o.Create("/staff", new { name = "Former", status = "left" });
        await Refused(o, "POST", "/invoices", new { kind = "invoice", date = Today, customerId = cust, staffId = person, vatApplicable = false, lines = new[] { new { description = "x", qty = 1, govFee = 0, serviceFee = 1, discount = 0 } } }, "has left");
    }

    [DbFact]
    public async Task Credit_openings_and_groups_are_protected()
    {
        var o = await app.Business();
        var staff = await app.Member(o, "staff");
        var acc = await app.Member(o, "accountant");
        await Refused(staff, "POST", "/customers", new { name = "x", creditLimit = 5000 }, "Only the owner");
        await Refused(o, "POST", "/customers", new { name = "x", openingBalance = 5 }, "Opening balances");
        await Refused(o, "POST", "/agents", new { name = "x", openingPayable = 5 }, "Opening balances");
        await Refused(o, "POST", "/staff", new { name = "x", advanceOpening = 5 }, "Opening balances");
        await Refused(o, "POST", "/owners", new { name = "x", openingBalance = 5 }, "Opening balances");
        await Refused(o, "POST", "/cash-books", new { name = "x", type = "debit", openingBalance = 5 }, "Opening balances");
        var group = await acc.Create("/customer-groups", new { name = "VIP" });
        Assert.Equal(403, await staff.Status("POST", "/customer-groups", new { name = "x" }));
        var id = await staff.Create("/customers", new { name = "Customer" });
        var c = await staff.Ok("GET", $"/customers/{id}");
        await staff.Ok("PUT", $"/customers/{id}", Edit(c, ("phone", "050")));
        foreach (var change in new (string, JsonNode?)[] { ("creditLimit", 9), ("creditMode", "block"), ("onHold", true), ("groupId", group.ToString()) })
            await Refused(staff, "PUT", $"/customers/{id}", Edit(c, change), "Only the owner");
        await Refused(o, "PUT", $"/customers/{id}", Edit(c, ("openingBalance", 1)), "Opening balances");
        await acc.Ok("PUT", $"/customers/{id}", Edit(c, ("creditLimit", 500), ("groupId", group.ToString())));
        // removing the group keeps the customer
        await acc.Ok("DELETE", $"/customer-groups/{group}");
        Assert.Equal(JsonValueKind.Null, (await o.Ok("GET", $"/customers/{id}")).GetProperty("groupId").ValueKind);
    }

    [DbFact]
    public async Task New_agent_settlement_keeps_old_balances()
    {
        var o = await app.Business();
        var cust = await o.Create("/customers", new { name = "c" });
        var agent = await o.Create("/agents", new { name = "Agent", commissionSettlement = "deducted" });
        var card = await o.Create("/cash-books", new { name = "Agent card", type = "debit", isServiceAgentCard = true });
        await o.Ok("POST", "/bulk-entry", new[] { Row(cust, agent, card, amount: 1000, commission: 60, fee: 5) });
        Assert.Equal((945m, 0m), (Num(await Agent(o, agent), "payable"), Num(await Agent(o, agent), "receivable")));
        await o.Ok("PUT", $"/agents/{agent}", Edit(await o.Ok("GET", $"/agents/{agent}"), ("commissionSettlement", "deferred")));
        Assert.Equal((945m, 0m), (Num(await Agent(o, agent), "payable"), Num(await Agent(o, agent), "receivable"))); // before P02 this became 1005 and 60
        await o.Ok("POST", "/bulk-entry", new[] { Row(cust, agent, card, amount: 1000, commission: 60, fee: 5) });
        Assert.Equal((945m + 1005m, 60m), (Num(await Agent(o, agent), "payable"), Num(await Agent(o, agent), "receivable")));
        Assert.Contains("entriesKeptAsBefore", Text(await o.Ok("GET", "/team/audit?take=300")).Replace("\\u0022", "\""));
    }

    [DbFact]
    public async Task One_pro_serves_many_companies_and_work_names_the_right_people()
    {
        Client o = await app.Business("A"), b = await app.Business("B");
        Guid c1 = await o.Create("/customers", new { name = "c1" }), c2 = await o.Create("/customers", new { name = "c2" }), c3 = await o.Create("/customers", new { name = "c3" });
        Guid k1 = await o.Create("/companies", new { name = "k1", customerId = c1 }), k2 = await o.Create("/companies", new { name = "k2", customerId = c2 });
        Guid e1 = await o.Create("/company-employees", new { name = "e1", companyId = k1 }), e2 = await o.Create("/company-employees", new { name = "e2", companyId = k2 });
        var pro = await o.Create("/representatives", new { name = "PRO", isPro = true, companyIds = new[] { k1, k2 } });
        var referrer = await o.Create("/representatives", new { name = "Friend", isPro = false, isReferrer = true, customerIds = new[] { c1 } });
        await Refused(b, "POST", "/representatives", new { name = "x", isPro = true, companyIds = new[] { k1 } }, "not found");
        await Refused(b, "POST", "/representatives", new { name = "x", isPro = true, customerIds = new[] { c1 } }, "not found");
        foreach (var (c, e) in new[] { (c1, e1), (c2, e2) })
        {
            await o.Ok("POST", "/bulk-entry", new[] { Row(c) });
            var rec = (await o.Ok("GET", $"/records?customer={c}"))[0].GetProperty("id").GetGuid();
            await o.Ok("PUT", $"/records/{rec}/people", new { beneficiaryId = e, representativeId = pro });
            await Refused(o, "PUT", $"/records/{rec}/people", new { beneficiaryId = e == e1 ? e2 : e1 }, "belongs to another customer");
            await Refused(o, "PUT", $"/records/{rec}/people", new { representativeId = referrer }, "not a PRO");
        }
        await o.Ok("POST", "/bulk-entry", new[] { Row(c3) });
        var third = (await o.Ok("GET", $"/records?customer={c3}"))[0].GetProperty("id").GetGuid();
        await Refused(o, "PUT", $"/records/{third}/people", new { representativeId = pro }, "not linked");
        Assert.Equal((100m, 100m), (await Owes(o, c1), await Owes(o, c2))); // each customer keeps an own statement
        await Refused(o, "DELETE", $"/representatives/{pro}", null, "Archive instead");
        var group = await o.Ok("POST", "/referral-groups", new { name = "g", representativeId = referrer, type = "fixed", perEntry = 5, customerIds = new[] { c1 } });
        Assert.Equal("Friend", group.GetProperty("to").GetString());
    }

    [DbFact]
    public async Task Changing_a_card_limit_does_not_change_the_debt()
    {
        var o = await app.Business();
        var card = await o.Create("/cash-books", new { name = "Visa", type = "credit", creditLimit = 10000 });
        Assert.Equal(0, await Book(o, card)); // a new card owes nothing
        await o.Ok("PUT", $"/cash-books/{card}", Edit(await o.Ok("GET", $"/cash-books/{card}"), ("creditLimit", 15000)));
        Assert.Equal(0, await Book(o, card)); // before P02 this became 5,000
    }

    // ---------------- W02, W06: services and rules ----------------

    private static readonly object Confirmed = new { on = true, confirmedBy = "Synthetic finance manager", confirmedOn = Today, reference = "Made-up letter" };
    private static async Task Auto(Client o, bool on) => await o.Ok("POST", "/service-rules/switch", on ? Confirmed : new { on });

    [DbFact]
    public async Task Rules_need_approval_and_protect_commission_fee_and_discount()
    {
        var o = await app.Business();
        Client acc = await app.Member(o, "accountant"), staff = await app.Member(o, "staff"), manager = await app.Member(o, "manager");
        Guid cust = await o.Create("/customers", new { name = "c" }), agent = await o.Create("/agents", new { name = "Agent" });
        Guid receipt = await acc.Create("/services", new { name = "Labour fee", aliases = new[] { "Labour receipt" } }), tasheel = await acc.Create("/services", new { name = "Tasheel", category = "Tasheel" });
        await Refused(acc, "POST", "/services", new { name = "labour-receipt" }, "already used");
        Assert.Equal(403, await staff.Status("POST", "/services", new { name = "x" }));

        await staff.Ok("POST", "/bulk-entry", new[] { Row(cust, agent, commission: 7, service: "Tasheel") }); // rules off: typed as before
        var old = (await o.Ok("GET", "/records"))[0].GetProperty("id").GetGuid();

        var rule = await acc.Create("/service-rules", new { kind = "agent", serviceItemId = tasheel, agentId = agent, commission = 60, agentFee = 5, effectiveFrom = "2026-01-01" });
        var step = await acc.Create("/service-rules", new { kind = "amount", serviceItemId = receipt, fromAmount = 3550.77m, targetServiceId = tasheel, effectiveFrom = "2026-01-01" });
        Assert.Equal(403, await acc.Status("POST", $"/service-rules/{rule}/approve"));
        Assert.Equal(400, await manager.Status("PUT", "/settings", Edit(await o.Ok("GET", "/settings"), ("autoRules", true))));
        await o.Ok("POST", $"/service-rules/{step}/approve");
        await Auto(o, true);
        await Refused(staff, "POST", "/bulk-entry", new[] { Row(cust, agent, commission: 60, fee: 5, service: "Tasheel") }, "commission 0.00"); // a draft does not count
        await o.Ok("POST", $"/service-rules/{rule}/approve", Confirmed);
        await Refused(acc, "PUT", $"/service-rules/{rule}", new { kind = "agent", serviceItemId = tasheel, commission = 1, effectiveFrom = "2026-01-01" }, "can't be changed");
        var twin = await acc.Create("/service-rules", new { kind = "agent", serviceItemId = tasheel, agentId = agent, commission = 61, effectiveFrom = "2026-02-01" });
        await Refused(acc, "POST", "/service-rules", new { kind = "agent", serviceItemId = tasheel, agentId = agent, commission = 62, effectiveFrom = "2026-01-01" }, "already an approved rule");

        var hint = (await staff.Ok("GET", $"/service-rules/resolve?service=Labour receipt&amount=3550.77&agentId={agent}&customerId={cust}")).GetProperty("answer");
        Assert.Equal(("Tasheel", 60m, 5m), (hint.GetProperty("service").GetString(), Num(hint, "commission"), Num(hint, "agentFee")));
        await staff.Ok("POST", "/bulk-entry", new[] { Row(cust, agent, amount: 3550.77m, commission: 60, fee: 5, service: "Labour receipt") });
        await Refused(staff, "POST", "/bulk-entry", new[] { Row(cust, agent, amount: 3550.76m, commission: 60, fee: 5, service: "Labour fee") }, "below the first step");
        await Refused(staff, "POST", "/bulk-entry", new[] { Row(cust, agent, amount: 3600, commission: 90, fee: 5, service: "Labour fee", reason: "I want to change this") }, "Ask the owner");
        await Refused(staff, "POST", "/bulk-entry", new[] { Row(cust, discount: 10, service: "Tasheel") }, "discount 0.00");
        await Refused(manager, "POST", "/bulk-entry", new[] { Row(cust, agent, amount: 3600, commission: 90, fee: 5, service: "Labour fee", reason: "short") }, "at least 10");
        await manager.Ok("POST", "/bulk-entry", new[] { Row(cust, agent, amount: 3600, commission: 90, fee: 5, service: "Labour fee", reason: "Special price agreed today") });
        // quick entry and later edits follow the same rule
        object quick(decimal commission) => new { date = Today, customerId = cust, application = "Tasheel", amount = 0, serviceCharge = 50, cusDiscount = 0, vatApplicable = false, vatInclusive = false, byAgent = true, agentId = agent, agentCommission = commission, agentFee = 5, completeNow = true, paid = 0 };
        await Refused(staff, "POST", "/quick-entry", quick(61), "commission 60.00");
        await staff.Ok("POST", "/quick-entry", quick(60));
        var rows = (await o.Ok("GET", "/records")).EnumerateArray().ToList();
        var labour = rows.Single(r => r.GetProperty("application").GetString() == "Labour receipt");
        Assert.Equal(tasheel, labour.GetProperty("serviceItemId").GetGuid());
        await Refused(staff, "PUT", $"/records/{labour.GetProperty("id").GetGuid()}", Edit(labour, ("agentCommission", 99)), "commission 60.00");
        await staff.Ok("PUT", $"/records/{labour.GetProperty("id").GetGuid()}", Edit(labour, ("applicationNo", "X")));
        var work = rows.Single(r => r.GetProperty("invoiceId").ValueKind == JsonValueKind.String).GetProperty("id").GetGuid();
        await Refused(staff, "POST", $"/work-items/{work}", new { agentId = agent, agentCommission = 61, agentFee = 5, action = "save" }, "commission 60.00");
        Assert.Contains("Special price agreed today", Text(await o.Ok("GET", "/records")));
        // a package: every step takes its own commission and fee; other values need a manager and a reason
        await o.Create("/packages", new { name = "Two steps", steps = new[] { new { description = "Labour fee", govFee = 3600, serviceCharge = 10 }, new { description = "Typing", govFee = 0, serviceCharge = 20 } } });
        object package(string? reason) => new { date = Today, customerId = cust, application = "Two steps", amount = 0, serviceCharge = 0, cusDiscount = 0, vatApplicable = false, vatInclusive = false, byAgent = true, agentId = agent, agentCommission = 999, agentFee = 0, completeNow = true, paid = 0, overrideReason = reason };
        await Refused(staff, "POST", "/quick-entry", package("I want to change this"), "Ask the owner");
        await staff.Ok("POST", "/quick-entry", package(null));
        var steps = (await o.Ok("GET", "/records")).EnumerateArray().Where(r => r.GetProperty("application").GetString() is "Labour fee" or "Typing").Where(r => r.GetProperty("invoiceId").ValueKind == JsonValueKind.String)
            .ToDictionary(r => r.GetProperty("application").GetString()!, r => (Num(r, "agentCommission"), Num(r, "agentFee")));
        Assert.Equal(((60m, 5m), (0m, 0m)), (steps["Labour fee"], steps["Typing"]));

        // a new rule and a new name change nothing that is already saved
        await o.Ok("POST", $"/service-rules/{twin}/approve", Confirmed);
        await acc.Ok("PUT", $"/services/{tasheel}", Edit(await acc.Ok("GET", $"/services/{tasheel}"), ("name", "Tasheel centre")));
        var after = (await o.Ok("GET", "/records")).EnumerateArray().ToDictionary(r => r.GetProperty("id").GetGuid());
        Assert.Equal((7m, "Tasheel", ""), (Num(after[old], "agentCommission"), after[old].GetProperty("application").GetString(), after[old].GetProperty("ruleSnapshot").GetString()));
        Assert.Equal(60m, Num(after[labour.GetProperty("id").GetGuid()], "agentCommission"));
        await Refused(acc, "DELETE", $"/services/{tasheel}", null, "Archive instead");
        await Refused(acc, "POST", $"/services/{tasheel}/archive", new { archive = true, reason = "not used" }, "amount rule leads");
        await Auto(o, false);
        await staff.Ok("POST", "/bulk-entry", new[] { Row(cust, agent, commission: 1, service: "Tasheel centre") });
    }

    [DbFact]
    public async Task Packages_are_checked_and_audited()
    {
        var o = await app.Business();
        await Refused(o, "POST", "/packages", new { name = "p", steps = new[] { new { description = "a", govFee = -1, serviceCharge = 1 } } }, "negative");
        var p = await o.Create("/packages", new { name = "p", steps = new[] { new { description = "a", govFee = 10, serviceCharge = 1 } } });
        await o.Ok("PUT", $"/packages/{p}", new { name = "p", steps = new[] { new { description = "a", govFee = 10, serviceCharge = 77 } } });
        var log = (await o.Ok("GET", "/team/audit?take=50")).EnumerateArray().First(a => a.GetProperty("entityType").GetString() == "Package" && a.GetProperty("action").GetString() == "modified").GetProperty("changes").GetString()!;
        var change = JsonNode.Parse(log)!;
        Assert.Equal((1m, 77m), ((decimal)change["from"]!["Steps"]![0]!["ServiceCharge"]!, (decimal)change["to"]!["Steps"]![0]!["ServiceCharge"]!));
    }

    // ---------------- W03, W07: opening balances ----------------

    private static readonly object[] T32 =
    [
        new { type = "customer", name = "Customer 1000", owesUs = 1000 }, new { type = "customer", name = "Advance 40", weOwe = 40 }, new { type = "agent", name = "Agent", weOwe = 500, owesUs = 50 },
        new { type = "cash", name = "Cash", balance = 200 }, new { type = "card", name = "Card", weOwe = 300, limit = 5000 }, new { type = "card", name = "Card 2000", weOwe = 2000, limit = 10000 },
        new { type = "loan", name = "Loan", weOwe = 7000 }, new { type = "partner", name = "Partner", balance = 900 }, new { type = "staff", name = "Person", owesUs = 30, balance = 20 },
        new { type = "company", name = "Company", customer = "Customer 1000" },
    ];

    [DbFact]
    public async Task Opening_balances_are_previewed_and_saved_once()
    {
        var o = await app.Business();
        foreach (var role in new[] { "manager", "accountant", "staff", "pro" }) Assert.Equal(403, await (await app.Member(o, role)).Status("GET", "/opening"));
        Assert.Equal(0, (await o.Ok("GET", "/customers")).GetArrayLength());
        var p = await o.Ok("POST", "/opening/preview", new { date = "2026-01-01", rows = T32 });
        var hash = p.GetProperty("hash").GetString();
        Assert.True(hash != null, Text(p));
        Assert.Equal(0, (await o.Ok("GET", "/customers")).GetArrayLength()); // a preview saves nothing
        await Refused(o, "POST", "/opening/save", new { date = "2026-01-01", rows = T32 }, "Preview the list first");
        await Refused(o, "POST", "/opening/save", new { date = "2026-01-01", rows = T32.Skip(1), hash }, "Nothing was saved"); // edited after the preview
        await Refused(o, "POST", "/opening/save", new { date = "2026-01-02", rows = T32, hash }, "Nothing was saved");
        // the same click five times: one batch
        var saves = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => o.Ok("POST", "/opening/save", new { date = "2026-01-01", rows = T32, hash })));
        Assert.Single(saves.Select(s => s.GetProperty("batch").GetProperty("id").GetGuid()).Distinct());
        Assert.Equal(4, saves.Count(s => s.GetProperty("already").GetBoolean()));

        // PB-T32 and PB-T33
        var books = (await o.Ok("GET", "/cash-books/summary")).EnumerateArray().ToDictionary(b => b.GetProperty("name").GetString()!);
        Assert.Equal((200m, 300m, 2000m, 8000m, 7000m), (Num(books["Cash"], "balance"), Num(books["Card"], "balance"), Num(books["Card 2000"], "balance"), Num(books["Card 2000"], "available"), Num(books["Loan"], "balance")));
        var agent = (await o.Ok("GET", "/reports/agents"))[0];
        Assert.Equal((500m, 50m), (Num(agent, "payable"), Num(agent, "receivable")));
        var customers = (await o.Ok("GET", "/reports/customers")).EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);
        Assert.Equal((1000m, -40m), (Num(customers["Customer 1000"], "balance"), Num(customers["Advance 40"], "balance")));
        var pl = await o.Ok("GET", "/reports/profit-loss?from=2025-01-01&to=2027-12-31");
        Assert.Equal((0m, 0m), (Num(pl, "profit"), Num(pl, "net")));
        Assert.Equal(0, (await o.Ok("GET", "/records")).GetArrayLength());
        var st = await o.Ok("GET", $"/reports/customers/{customers["Customer 1000"].GetProperty("id").GetGuid()}/statement");
        Assert.Equal((1000m, 0), (Num(st, "opening"), st.GetProperty("lines").GetArrayLength()));

        // the same file again, a changed file, another date
        var again = await o.Ok("POST", "/opening/preview", new { date = "2026-01-01", rows = T32 });
        Assert.Equal(JsonValueKind.Null, again.GetProperty("hash").ValueKind);
        Assert.Contains("already saved", Text(again));
        var changed = await o.Ok("POST", "/opening/preview", new { date = "2026-01-01", rows = new object[] { new { type = "customer", name = "customer 1000", owesUs = 1 } } });
        Assert.Contains("already has an opening balance", Text(changed));
        Assert.Contains("The opening date of this business is", Text(await o.Ok("POST", "/opening/preview", new { date = "2026-02-01", rows = new object[] { new { type = "customer", name = "n", owesUs = 1 } } })));

        var log = (await o.Ok("GET", "/opening")).GetProperty("batches")[0];
        Assert.Equal((1080m, 9840m, 220m, 900m, 10), (Num(log, "owesUs"), Num(log, "weOwe"), Num(log, "cash"), Num(log, "capital"), log.GetProperty("accounts").GetInt32()));
        Assert.Equal("Synthetic business owner", log.GetProperty("savedByName").GetString());
        foreach (var sql in new[] { "UPDATE opening_batches SET reason = 'x'", "DELETE FROM opening_batches" })
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => AppFixture.Sql(app.AppDb, $"SET app.tenant_id = '{o.TenantId}'; {sql}"))).SqlState);
        await Refused(o, "DELETE", $"/customers/{customers["Advance 40"].GetProperty("id").GetGuid()}", null, "Archive instead");
    }

    [DbFact]
    public async Task One_bad_row_or_a_changed_account_stops_the_whole_list()
    {
        var o = await app.Business();
        object[] bad =
        [
            new { type = "customer", name = "Good", owesUs = 5 }, new { type = "customer", name = "Both", owesUs = 5, weOwe = 5 }, new { type = "customer", name = "Minus", owesUs = -5 }, new { type = "agent", name = "Decimals", weOwe = 5.001m },
            new { type = "card", name = "No limit", weOwe = 5 }, new { type = "customer", name = "Twice", owesUs = 1 }, new { type = "customer", name = "twice", owesUs = 2 }, new { type = "company", name = "K", customer = "Nobody" },
            new { type = "other", name = "x" }, new { type = "customer", owesUs = 3 }, new { type = "loan", name = "Cash", weOwe = 3 }, new { type = "customer", name = "Side", balance = 3 },
        ];
        var p = await o.Ok("POST", "/opening/preview", new { date = "2026-01-01", rows = bad });
        var states = p.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("state").GetString()).ToList();
        Assert.True(states[0] == "new" && states.Skip(1).All(s => s == "error"), Text(p));
        Assert.Equal(JsonValueKind.Null, p.GetProperty("hash").ValueKind);
        await Refused(o, "POST", "/opening/save", new { date = "2026-01-01", rows = bad, hash = new string('0', 64) }, "Nothing was saved");
        Assert.Equal(0, (await o.Ok("GET", "/customers")).GetArrayLength());
        Assert.Contains("future", Text(await o.Ok("POST", "/opening/preview", new { date = Day(2), rows = bad })));

        // somebody adds the account between preview and save
        object[] one = [new { type = "customer", name = "Race", owesUs = 5 }];
        var hash = (await o.Ok("POST", "/opening/preview", new { date = "2026-01-01", rows = one })).GetProperty("hash").GetString();
        var id = await o.Create("/customers", new { name = "Race" });
        await Refused(o, "POST", "/opening/save", new { date = "2026-01-01", rows = one, hash }, "changed after the preview");
        Assert.Equal(0, await Owes(o, id));
        // an error of the database in the middle of the save leaves nothing behind
        object[] two = [new { type = "customer", name = "First", owesUs = 5 }, new { type = "agent", name = "Second", weOwe = 5 }];
        hash = (await o.Ok("POST", "/opening/preview", new { date = "2026-01-01", rows = two })).GetProperty("hash").GetString();
        await AppFixture.Sql(app.AdminDb, $"ALTER TABLE opening_batches ADD CONSTRAINT test_stop CHECK (tenant_id <> '{o.TenantId}')");
        try { Assert.Equal(500, await o.Status("POST", "/opening/save", new { date = "2026-01-01", rows = two, hash })); }
        finally { await AppFixture.Sql(app.AdminDb, "ALTER TABLE opening_batches DROP CONSTRAINT test_stop"); }
        Assert.Equal((1, 0), ((await o.Ok("GET", "/customers")).GetArrayLength(), (await o.Ok("GET", "/agents")).GetArrayLength()));
        Assert.False((await o.Ok("POST", "/opening/save", new { date = "2026-01-01", rows = two, hash })).GetProperty("already").GetBoolean()); // and the same preview still works
        var other = await app.Business("Other");
        Assert.Equal(0, (await other.Ok("GET", "/opening")).GetProperty("batches").GetArrayLength());
        await Refused(other, "POST", "/opening/correct", new { type = "customer", id, owesUs = 9, reason = "wrong business" }, "not found");
    }

    /// <summary>PB-T35.</summary>
    [DbFact]
    public async Task Corrections_need_a_reason_and_keep_old_and_new()
    {
        var o = await app.Business();
        object[] rows = [new { type = "customer", name = "Customer", owesUs = 1000 }];
        var hash = (await o.Ok("POST", "/opening/preview", new { date = "2026-01-01", rows })).GetProperty("hash").GetString();
        await o.Ok("POST", "/opening/save", new { date = "2026-01-01", rows, hash });
        var id = (await o.Ok("GET", "/customers"))[0].GetProperty("id").GetGuid();
        var seen = new { owesUs = 1000, weOwe = 0, balance = 0, limit = 0 };
        await Refused(o, "POST", "/opening/correct", new { type = "customer", id, owesUs = 1200, reason = "123456789", seen }, "at least 10");
        Assert.Equal(1000, await Owes(o, id));
        await Refused(o, "POST", "/opening/correct", new { type = "customer", id, owesUs = 1000, reason = "1234567890", seen }, "same as before");
        await o.Ok("POST", "/opening/correct", new { type = "customer", id, owesUs = 1200, reason = "1234567890", seen });
        Assert.Equal(1200, await Owes(o, id));
        var b = (await o.Ok("GET", "/opening")).GetProperty("batches")[0];
        var row = b.GetProperty("rows")[0];
        Assert.Equal(("correction", 1000m, 1200m, "1234567890", 200m), (b.GetProperty("kind").GetString(), Num(row, "oldOwesUs"), Num(row, "owesUs"), b.GetProperty("reason").GetString(), Num(b, "owesUs")));
        await o.Ok("POST", "/opening/date", new { date = "2026-01-15", reason = "Date typed wrong at first" });
        Assert.Equal("2026-01-15", (await o.Ok("GET", "/opening")).GetProperty("date").GetString());
        await Refused(o, "PUT", "/settings", Edit(await o.Ok("GET", "/settings"), ("businessName", "")), "business name");
        await o.Ok("PUT", "/settings", Edit(await o.Ok("GET", "/settings"), ("openingDate", "2020-01-01"), ("mobile", "050")));
        Assert.Equal("2026-01-15", (await o.Ok("GET", "/settings")).GetProperty("openingDate").GetString()); // the settings page can't move it
    }

    // ---------------- W04: settings history ----------------

    [DbFact]
    public async Task Settings_changes_are_versioned_and_money_settings_need_an_approver()
    {
        var o = await app.Business();
        Client manager = await app.Member(o, "manager"), cfo = await app.Member(o, "cfo"), acc = await app.Member(o, "accountant");
        Assert.Equal(403, await acc.Status("GET", "/settings/revisions"));
        var start = await manager.Ok("GET", "/settings");
        await manager.Ok("PUT", "/settings", Edit(start, ("tradeName", "Trade")));
        await Refused(o, "PUT", "/settings", Edit(start, ("tradeName", "Lost update"), ("version", 5)), "Someone else changed");
        var now = await manager.Ok("GET", "/settings");
        foreach (var change in new (string, JsonNode?)[] { ("vatRate", 6), ("iban", "AE"), ("approvals", true), ("defaultAgentCommission", 5) })
            await Refused(manager, "PUT", "/settings", Edit(now, change), "Only the owner or CFO");

        await Refused(manager, "POST", "/settings/revisions", new { changes = new { vatRate = 101 }, reason = "test", version = 1 }, "between 0 and 100");
        await Refused(manager, "POST", "/settings/revisions", new { changes = new { version = 9 }, reason = "test", version = 1 }, "Unknown setting");
        await Refused(manager, "POST", "/settings/revisions", new { changes = new { vatRate = "abc" }, reason = "test", version = 1 }, "not valid");
        await Refused(manager, "POST", "/settings/revisions", new { changes = new { vatRate = 6 }, effectiveFrom = Day(-1), reason = "test", version = 1 }, "past");
        var asked = await manager.Ok("POST", "/settings/revisions", new { changes = new { vatRate = 6 }, reason = "New rate", version = 1 });
        Assert.Equal("proposed", asked.GetProperty("status").GetString());
        Assert.Equal(5m, Num(await o.Ok("GET", "/settings"), "vatRate"));
        Assert.Equal(403, await manager.Status("POST", $"/settings/revisions/{asked.GetProperty("id").GetGuid()}/approve", new { }));

        var cust = await o.Create("/customers", new { name = "c" });
        var inv = await o.Create("/invoices", Invoice(cust));
        await cfo.Ok("POST", $"/settings/revisions/{asked.GetProperty("id").GetGuid()}/approve", new { note = "ok" });
        Assert.Equal(6m, Num(await o.Ok("GET", "/settings"), "vatRate"));
        Assert.Equal(5m, Num((await o.Ok("GET", $"/invoices/{inv}")).GetProperty("invoice"), "vat")); // the issued invoice keeps its amount

        // a later first day
        var later = await o.Ok("POST", "/settings/revisions", new { changes = new { vatRate = 7 }, effectiveFrom = Day(3), reason = "Announced", version = 2 });
        Assert.Equal(("scheduled", 6m), (later.GetProperty("status").GetString(), Num(await o.Ok("GET", "/settings"), "vatRate")));
        await AppFixture.Sql(app.AdminDb, $"UPDATE settings_revisions SET effective_from = '{Today}' WHERE id = '{later.GetProperty("id").GetGuid()}'; UPDATE tenants SET next_settings_on = '{Today}' WHERE id = '{o.TenantId}'");
        var both = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => acc.Ok("GET", "/settings"))); // the first requests of that day
        Assert.All(both, s => Assert.Equal(7m, Num(s, "vatRate")));
        var stop = await o.Ok("POST", "/settings/revisions", new { changes = new { vatRate = 8 }, effectiveFrom = Day(9), reason = "Mistake", version = 3 });
        await o.Ok("POST", $"/settings/revisions/{stop.GetProperty("id").GetGuid()}/cancel", new { });

        var h = await o.Ok("GET", "/settings/revisions");
        var applied = h.GetProperty("revisions").EnumerateArray().Where(r => r.GetProperty("status").GetString() == "applied").OrderBy(r => r.GetProperty("version").GetInt32()).ToList();
        Assert.Equal(new[] { 1, 2, 3 }, applied.Select(r => r.GetProperty("version").GetInt32()));
        Assert.Equal(("manager person", "cfo person"), (applied[1].GetProperty("proposedBy").GetString(), applied[1].GetProperty("decidedBy").GetString()));
        Assert.Equal((5m, 6m), (Num(applied[1].GetProperty("changes").GetProperty("vatRate"), "from"), Num(applied[1].GetProperty("changes").GetProperty("vatRate"), "to")));
        Assert.Contains("TRN", Text(h.GetProperty("missing")));
        Assert.Contains("\"entityType\":\"Settings\"", Text(await o.Ok("GET", "/team/audit?take=300")));
        Assert.Equal(400, await o.Status("POST", $"/settings/revisions/{later.GetProperty("id").GetGuid()}/approve", new { }));
    }

    [DbFact]
    public async Task An_issued_invoice_keeps_the_business_name_and_wording_of_its_day()
    {
        var o = await app.Business("Old name");
        await o.Ok("PUT", "/settings", Edit(await o.Ok("GET", "/settings"), ("invoiceTerms", "Old terms"), ("iban", "OLD")));
        var cust = await o.Create("/customers", new { name = "c" });
        var inv = await o.Create("/invoices", Invoice(cust));
        await o.Ok("PUT", "/settings", Edit(await o.Ok("GET", "/settings"), ("businessName", "New name"), ("invoiceTerms", "New terms"), ("iban", "NEW"), ("trn", "SYNTHETIC-TRN")));
        async Task<string> Printed(Guid id) { var s = (await o.Ok("GET", $"/invoices/{id}")).GetProperty("settings"); return string.Join("|", new[] { "businessName", "invoiceTerms", "iban", "trn" }.Select(k => s.GetProperty(k).GetString())); }
        Assert.Equal("Old name|Old terms|NEW|SYNTHETIC-TRN", await Printed(inv)); // the bank account and a value that was empty are always the present ones
        Assert.Equal("New name|New terms|NEW|SYNTHETIC-TRN", await Printed(await o.Create("/invoices", Invoice(cust))));
    }

    // ---------------- backup ----------------

    [DbFact]
    public async Task Backup_carries_the_new_tables_and_the_same_balances()
    {
        var a = await app.Business("From");
        object[] rows = [new { type = "customer", name = "Customer", owesUs = 1000 }, new { type = "card", name = "Card", weOwe = 300, limit = 5000 }, new { type = "agent", name = "Agent", weOwe = 5 }];
        var hash = (await a.Ok("POST", "/opening/preview", new { date = "2026-01-01", rows })).GetProperty("hash").GetString();
        await a.Ok("POST", "/opening/save", new { date = "2026-01-01", rows, hash });
        Guid cust = (await a.Ok("GET", "/customers"))[0].GetProperty("id").GetGuid(), agent = (await a.Ok("GET", "/agents"))[0].GetProperty("id").GetGuid();
        var service = await a.Create("/services", new { name = "Tasheel", aliases = new[] { "TSH" } });
        var rule = await a.Create("/service-rules", new { kind = "agent", serviceItemId = service, agentId = agent, commission = 60, effectiveFrom = "2026-01-01" });
        await a.Ok("POST", $"/service-rules/{rule}/approve");
        var pro = await a.Create("/representatives", new { name = "PRO", isPro = true, customerIds = new[] { cust } });
        await a.Ok("PUT", "/settings", Edit(await a.Ok("GET", "/settings"), ("invoiceTerms", "Terms")));
        await Auto(a, true);
        await a.Ok("POST", "/bulk-entry", new[] { Row(cust, agent, commission: 60, service: "TSH") });
        await a.Create("/invoices", Invoice(cust));
        var b = await app.Business("To");
        await b.Ok("PUT", "/settings", Edit(await b.Ok("GET", "/settings"), ("mobile", "1")));
        await b.Ok("POST", "/data/import", await a.Text("/data/export"));
        foreach (var path in new[] { "/reports/customers", "/reports/agents", "/cash-books/summary" })
        {
            string Plain(JsonElement e) => string.Join(";", e.EnumerateArray().Select(x => string.Join(",", x.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number || p.Name == "name").Select(p => p.Value.ToString()))).Order());
            Assert.Equal(Plain(await a.Ok("GET", path)), Plain(await b.Ok("GET", path)));
        }
        var ba = (await b.Ok("GET", "/agents"))[0].GetProperty("id").GetGuid();
        Assert.Equal(60m, Num((await b.Ok("GET", $"/service-rules/resolve?service=TSH&agentId={ba}")).GetProperty("answer"), "commission"));
        Assert.Equal(1, (await b.Ok("GET", "/opening")).GetProperty("batches").GetArrayLength());
        Assert.Equal((await b.Ok("GET", "/customers"))[0].GetProperty("id").GetGuid(), (await b.Ok("GET", "/representatives"))[0].GetProperty("customerIds")[0].GetGuid());
        var doc = await b.Ok("GET", $"/invoices/{(await b.Ok("GET", "/invoices"))[0].GetProperty("id").GetGuid()}");
        Assert.Equal(("From", "Terms"), (doc.GetProperty("settings").GetProperty("businessName").GetString(), doc.GetProperty("settings").GetProperty("invoiceTerms").GetString()));
        Assert.DoesNotContain(cust.ToString(), Text(await b.Ok("GET", "/opening")));
    }
}
