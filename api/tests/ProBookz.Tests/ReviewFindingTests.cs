using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using ProBookz.Infrastructure;

namespace ProBookz.Tests;

/// <summary>The findings of the independent P02 review (sections 4 to 6), each with the cases that must fail. Made-up data only.</summary>
[Collection("app")]
public class ReviewFindingTests(AppFixture app)
{
    private static readonly string Today = Day(0);
    private static string Day(int add) => LedgerLoader.DubaiNow().AddDays(add).ToString("yyyy-MM-dd");
    private static decimal Num(JsonElement e, string k) => e.GetProperty(k).GetDecimal();
    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();
    private static string Text(JsonElement e) => System.Text.RegularExpressions.Regex.Unescape(e.ToString());
    private static JsonObject Edit(JsonElement row, params (string Key, JsonNode? Value)[] changes)
    {
        var o = JsonNode.Parse(row.GetRawText())!.AsObject();
        foreach (var (k, v) in changes) o[k] = v?.DeepClone();
        return o;
    }
    private static async Task Refused(Client c, string method, string path, object? body, string because)
    {
        var (s, b) = await c.Call(method, path, body);
        Assert.True(s == 400 && Text(b).Contains(because), $"{method} {path} answered {s}: {Text(b)}");
    }
    private static async Task<JsonElement> Settings(Client c) => await c.Ok("GET", "/settings");
    private static async Task<int> Version(Client c) => (await Settings(c)).GetProperty("version").GetInt32();
    private static object On(string by = "Synthetic finance manager", string? on = null, string reference = "Made-up letter 1") => new { on = true, confirmedBy = by, confirmedOn = on ?? Today, reference };

    private static object Bulk(Guid customer, decimal charge, decimal discount = 0, string? reason = null, string service = "Typing") => new[] { new
        { date = Today, customerId = customer, application = service, amount = 0, cusDiscount = discount, serviceCharge = charge, agentCommission = 0, agentFee = 0, vat = false, overrideReason = reason } };
    private static object Quick(Guid customer, decimal charge, decimal discount = 0, string? reason = null, bool inclusive = false, string service = "Typing") => new
        { date = Today, customerId = customer, application = service, amount = 0, serviceCharge = charge, cusDiscount = discount, vatApplicable = inclusive, vatInclusive = inclusive, byAgent = false, agentCommission = 0, agentFee = 0, completeNow = true, paid = 0, overrideReason = reason };
    private static object Doc(Guid customer, decimal charge, decimal discount = 0, decimal qty = 1, string? reason = null, bool inclusive = false, string kind = "invoice", Guid? line = null, string? note = null) => new
        { kind, date = Today, customerId = customer, vatApplicable = inclusive, vatInclusive = inclusive, note, overrideReason = reason, lines = new[] { new { id = line, description = "Typing", qty, govFee = 0, serviceFee = charge, discount } } };

    /// <summary>One customer with an agreed price of 100 and a discount of 10; everybody else pays 120.</summary>
    private async Task<(Client Owner, Client Staff, Guid Customer, Guid Other, Guid Service)> Priced(bool on = true)
    {
        var o = await app.Business();
        Guid customer = await o.Create("/customers", new { name = "Agreed price" }), other = await o.Create("/customers", new { name = "Other" }), service = await o.Create("/services", new { name = "Typing" });
        foreach (var rule in new object[] { new { kind = "customer", serviceItemId = service, customerId = customer, serviceCharge = 100, discount = 10, effectiveFrom = "2026-01-01" }, new { kind = "customer", serviceItemId = service, serviceCharge = 120, effectiveFrom = "2026-01-01" } })
            await o.Ok("POST", $"/service-rules/{await o.Create("/service-rules", rule)}/approve");
        if (on) await o.Ok("POST", "/service-rules/switch", On());
        return (o, await app.Member(o, "staff"), customer, other, service);
    }

    // ---------- section 4: service charge and discount against the rule, on every route (GAP-064) ----------

    [DbFact]
    public async Task The_price_of_the_rule_holds_on_every_route()
    {
        var (o, staff, customer, other, _) = await Priced();
        const string reason = "Agreed by phone with the owner";
        foreach (var (path, body) in new (string, Func<decimal, decimal, string?, object>)[]
        {
            ("/bulk-entry", (c, d, r) => Bulk(customer, c, d, r)), ("/quick-entry", (c, d, r) => Quick(customer, c, d, r)), ("/invoices", (c, d, r) => Doc(customer, c, d, reason: r)),
            ("/invoices", (c, d, r) => Doc(customer, c, d, reason: r, kind: "quotation")),
        })
        {
            await staff.Ok("POST", path, body(100, 10, null));
            await Refused(staff, "POST", path, body(99.99m, 10, null), "service charge 100.00, not 99.99");
            await Refused(staff, "POST", path, body(150, 10, null), "service charge 100.00, not 150.00");
            await Refused(staff, "POST", path, body(100, 0, null), "discount 10.00, not 0.00");
            await Refused(staff, "POST", path, body(150, 10, reason), "Ask the owner");
            await Refused(o, "POST", path, body(150, 10, "short"), "at least 10");
            await o.Ok("POST", path, body(150, 10, reason));
        }
        await Refused(staff, "POST", "/bulk-entry", Bulk(other, 100), "service charge 120.00"); // the price of another customer
        await staff.Ok("POST", "/bulk-entry", Bulk(other, 77, service: "Not in the list")); // no rule: typed by hand

        // amounts typed with VAT inside, and more than one piece
        await staff.Ok("POST", "/quick-entry", Quick(customer, 100, 10, inclusive: true));
        await Refused(staff, "POST", "/quick-entry", Quick(customer, 95.24m, 10, inclusive: true), "service charge 100.00");
        await staff.Ok("POST", "/invoices", Doc(customer, 100, 10, qty: 3, inclusive: true));
        await Refused(staff, "POST", "/invoices", Doc(customer, 95.24m, 10, inclusive: true), "service charge 100.00");

        // the entry keeps what the rule said, what was saved and why
        var saved = (await o.Ok("GET", "/records")).EnumerateArray().Where(r => Num(r, "serviceCharge") == 150).Select(r => JsonNode.Parse(r.GetProperty("ruleSnapshot").GetString()!)!).ToList();
        Assert.Equal(3, saved.Count);
        Assert.All(saved, s => Assert.Equal((100m, 150m, reason), ((decimal)s["byRule"]!["serviceCharge"]!, (decimal)s["changed"]!["saved"]!["serviceCharge"]!, (string)s["changed"]!["reason"]!)));
        Assert.All(saved, s => Assert.NotEmpty(s["rules"]!.AsArray()));
    }

    [DbFact]
    public async Task A_changed_price_is_checked_and_an_old_one_stays()
    {
        var (o, staff, customer, _, _) = await Priced(on: false);
        await staff.Ok("POST", "/bulk-entry", Bulk(customer, 80)); // before the rules were on
        var entry = (await o.Ok("GET", "/records"))[0];
        var inv = await staff.Create("/invoices", Doc(customer, 80));
        var quote = await staff.Create("/invoices", Doc(customer, 70, kind: "quotation"));
        await o.Ok("POST", "/service-rules/switch", On());

        await staff.Ok("PUT", $"/records/{Id(entry)}", Edit(entry, ("applicationNo", "A1")));
        await Refused(staff, "PUT", $"/records/{Id(entry)}", Edit(entry, ("serviceCharge", 81)), "service charge 100.00, not 81.00");
        var line = Id((await o.Ok("GET", $"/invoices/{inv}")).GetProperty("invoice").GetProperty("lines")[0]);
        await staff.Ok("PUT", $"/invoices/{inv}", Doc(customer, 80, line: line, note: "Only the note"));
        await Refused(staff, "PUT", $"/invoices/{inv}", Doc(customer, 81, line: line), "service charge 100.00, not 81.00");
        // the quotation was promised at 70
        var made = await staff.Ok("POST", $"/invoices/{quote}/convert");
        Assert.Equal(70, Num(made, "total"));

        // choosing an agent later keeps the note about the price
        await o.Ok("PUT", $"/invoices/{inv}", Doc(customer, 60, line: line, reason: "Regular customer, agreed today"));
        var agent = await o.Create("/agents", new { name = "Agent" });
        var work = (await o.Ok("GET", "/work-items?show=all")).EnumerateArray().Single(r => Num(r, "serviceCharge") == 60);
        await staff.Ok("POST", $"/work-items/{Id(work)}", new { agentId = agent, agentCommission = 0, agentFee = 0, action = "save" });
        Assert.Contains("Regular customer, agreed today", (await o.Ok("GET", "/records")).EnumerateArray().Single(r => Id(r) == Id(work)).GetProperty("ruleSnapshot").GetString());
    }

    // ---------- section 4: who sees the rules (GAP-097) ----------

    [DbFact]
    public async Task A_role_gets_only_the_rule_values_it_works_with()
    {
        var (o, staff, customer, _, service) = await Priced(on: false);
        var pro = await app.Member(o, "pro");
        var agent = await o.Create("/agents", new { name = "Agent" });
        await o.Ok("POST", $"/service-rules/{await o.Create("/service-rules", new { kind = "agent", serviceItemId = service, agentId = agent, commission = 60, agentFee = 5, effectiveFrom = "2026-01-01" })}/approve");
        var ask = $"/service-rules/resolve?service=Typing&agentId={agent}&customerId={customer}";
        async Task<JsonElement> Answer(Client c) => (await c.Ok("GET", ask)).GetProperty("answer");

        // while the rules are off nobody needs them to enter a job
        foreach (var c in new[] { staff, pro }) Assert.Equal(JsonValueKind.Null, (await Answer(c)).ValueKind);
        foreach (var role in new[] { "manager", "cfo", "accountant" }) Assert.Equal(100, Num(await Answer(await app.Member(o, role)), "serviceCharge"));
        await o.Ok("POST", "/service-rules/switch", On());

        Assert.Equal(2, (await Answer(o)).GetProperty("ruleIds").GetArrayLength());
        var s = await Answer(staff);
        Assert.Equal((100m, 10m, 60m, 5m, 0), (Num(s, "serviceCharge"), Num(s, "discount"), Num(s, "commission"), Num(s, "agentFee"), s.GetProperty("ruleIds").GetArrayLength()));
        var p = await Answer(pro);
        Assert.Equal((60m, 5m, 0), (Num(p, "commission"), Num(p, "agentFee"), p.GetProperty("ruleIds").GetArrayLength()));
        foreach (var hidden in new[] { "serviceCharge", "discount" }) Assert.Equal(JsonValueKind.Null, p.GetProperty(hidden).ValueKind);

        // the same for what was used on a saved entry, in the lists and in the answer to a change
        await o.Ok("POST", "/invoices", Doc(customer, 150, 10, reason: "Special price for this job"));
        async Task<string> Used(Client c, string path) => (await c.Ok("GET", path))[0].GetProperty("ruleSnapshot").GetString()!;
        Assert.Contains("byRule", await Used(o, "/work-items"));
        foreach (var path in new[] { "/records", "/work-items" })
        {
            var used = await Used(staff, path);
            Assert.True(used.Contains("Special price for this job") && !used.Contains("byRule") && !used.Contains("rules\""), used);
        }
        Assert.Equal("", await Used(pro, "/work-items"));
        var work = (await pro.Ok("GET", "/work-items"))[0];
        var after = await pro.Ok("POST", $"/work-items/{Id(work)}", new { agentId = agent, agentCommission = 60, agentFee = 5, action = "save" });
        Assert.Equal("", after.GetProperty("ruleSnapshot").GetString());
        Assert.Contains("byRule", await Used(o, "/records")); // it is only hidden, not lost
        Assert.Equal(403, await staff.Status("GET", "/service-rules"));

        // another business: neither the rules nor the prices of a customer or agent id from here
        var b = await app.Business("Other business");
        var foreign = await Answer(b);
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, 0), (foreign.GetProperty("serviceCharge").ValueKind, foreign.GetProperty("commission").ValueKind, foreign.GetProperty("ruleIds").GetArrayLength()));
    }

    // ---------- section 4: switching the rules on needs a recorded confirmation (GAP-094) ----------

    [DbFact]
    public async Task Rules_are_switched_on_only_with_a_recorded_confirmation()
    {
        var o = await app.Business();
        Client manager = await app.Member(o, "manager"), cfo = await app.Member(o, "cfo");
        var service = await o.Create("/services", new { name = "Typing" });
        async Task<bool> IsOn() => (await Settings(o)).GetProperty("autoRules").GetBoolean();

        // no way around it
        await Refused(o, "PUT", "/settings", Edit(await Settings(o), ("autoRules", true)), "in Service rules");
        foreach (var day in new[] { 0, 3 }) await Refused(o, "POST", "/settings/revisions", new { changes = new { autoRules = true }, effectiveFrom = Day(day), reason = "Switch on", version = await Version(o) }, "in Service rules");
        await Refused(o, "POST", "/service-rules/switch", On(), "no approved rule");
        var rule = await o.Create("/service-rules", new { kind = "customer", serviceItemId = service, serviceCharge = 100, effectiveFrom = "2026-01-01" });
        await o.Ok("POST", $"/service-rules/{rule}/approve"); // rules are off: no confirmation needed
        Assert.Equal(403, await manager.Status("POST", "/service-rules/switch", On()));
        await Refused(o, "POST", "/service-rules/switch", On(by: " "), "who confirmed");
        await Refused(o, "POST", "/service-rules/switch", On(on: Day(1)), "in the future");
        await Refused(o, "POST", "/service-rules/switch", On(reference: "-"), "written confirmation");
        Assert.False(await IsOn());

        await cfo.Ok("POST", "/service-rules/switch", On());
        Assert.True(await IsOn());
        await Refused(o, "POST", "/service-rules/switch", On(), "already on");
        var history = (await o.Ok("GET", "/settings/revisions")).GetProperty("revisions")[0];
        Assert.Contains("Confirmed by Synthetic finance manager", history.GetProperty("reason").GetString());
        async Task<List<JsonNode>> Log() => (await o.Ok("GET", "/team/audit?take=300")).EnumerateArray().Where(a => a.GetProperty("entityType").GetString() == "ServiceRulesConfirmation").Select(a => JsonNode.Parse(a.GetProperty("changes").GetString()!)!).ToList();
        var log = Assert.Single(await Log());
        Assert.Equal((rule, "Made-up letter 1"), ((Guid)Assert.Single(log["rules"]!.AsArray())!["Id"]!, (string)log["reference"]!));

        // a rule that is added later needs it as well
        var next = await o.Create("/service-rules", new { kind = "customer", serviceItemId = service, serviceCharge = 110, effectiveFrom = Today });
        await Refused(o, "POST", $"/service-rules/{next}/approve", null, "who confirmed");
        await o.Ok("POST", $"/service-rules/{next}/approve", new { confirmedBy = "Synthetic finance manager", confirmedOn = Today, reference = "Made-up letter 2" });
        Assert.Equal(new[] { 1, 2 }, (await Log()).Select(l => l["rules"]!.AsArray().Count).Order());
        Assert.Equal(2, (await Log()).Select(l => (string)l["fingerprint"]!).Distinct().Count());

        // off is always possible, also on the settings page; a copy of the business starts with the rules off
        var fresh = await app.Business("Fresh");
        await fresh.Ok("POST", "/data/import", await o.Text("/data/export"));
        Assert.False((await Settings(fresh)).GetProperty("autoRules").GetBoolean());
        await o.Ok("PUT", "/settings", Edit(await Settings(o), ("autoRules", false)));
        Assert.False(await IsOn());
    }

    // ---------- section 6: settings version (GAP-095) ----------

    [DbFact]
    public async Task An_old_missing_or_zero_version_never_overwrites_the_settings()
    {
        var o = await app.Business();
        var old = await Settings(o);
        await o.Ok("PUT", "/settings", Edit(old, ("mobile", "1")));
        var now = await Settings(o);
        Assert.Equal(1, now.GetProperty("version").GetInt32());
        var none = Edit(now, ("mobile", "2")); none.Remove("version");
        foreach (var body in new[] { Edit(old, ("mobile", "2")), Edit(now, ("mobile", "2"), ("version", 0)), none, Edit(now, ("mobile", "2"), ("version", 2)) })
            await Refused(o, "PUT", "/settings", body, "Someone else changed");
        foreach (var body in new object[] { new { changes = new { mobile = "2" }, reason = "test" }, new { changes = new { mobile = "2" }, reason = "test", version = 0 } })
            await Refused(o, "POST", "/settings/revisions", body, "Someone else changed");
        Assert.Equal("1", (await Settings(o)).GetProperty("mobile").GetString());

        // two people at the same moment: one is saved, the other one is told
        var both = await Task.WhenAll(new[] { ("mobile", "A"), ("phone", "B") }.Select(x => o.Status("PUT", "/settings", Edit(now, (x.Item1, x.Item2)))));
        Assert.Equal(new[] { 200, 400 }, both.Order());
        Assert.Equal(2, await Version(o));
    }

    // ---------- section 6: planned changes that meet another change (GAP-096) ----------

    private async Task ItIs(Client o, params (Guid Revision, int DaysAgo)[] due)
    {
        foreach (var (id, ago) in due) await AppFixture.Sql(app.AdminDb, $"UPDATE settings_revisions SET effective_from = '{Day(-ago)}' WHERE id = '{id}'; UPDATE tenants SET next_settings_on = '{Day(-ago)}' WHERE id = '{o.TenantId}'");
    }
    private static async Task<JsonElement> Revision(Client o, Guid id) => (await o.Ok("GET", "/settings/revisions")).GetProperty("revisions").EnumerateArray().Single(r => Id(r) == id);
    private static async Task<Guid> Plan(Client c, object changes, int days, string reason = "Announced") => Id(await c.Ok("POST", "/settings/revisions", new { changes, effectiveFrom = Day(days), reason, version = await Version(c) }));

    [DbFact]
    public async Task A_planned_change_never_starts_over_another_value()
    {
        var o = await app.Business();
        var plan = await Plan(o, new { vatRate = 6, invoiceTerms = "New terms" }, 3);
        await o.Ok("PUT", "/settings", Edit(await Settings(o), ("vatRate", 8))); // changed after the approval
        Assert.Equal(8, Num((await Revision(o, plan)).GetProperty("now"), "vatRate")); // the list warns before the day comes
        await ItIs(o, (plan, 0));
        var s = await Settings(o);
        Assert.Equal((8m, ""), (Num(s, "vatRate"), s.GetProperty("invoiceTerms").GetString())); // nothing of it, also not the other half
        var r = await Revision(o, plan);
        Assert.Equal("conflict", r.GetProperty("status").GetString());
        Assert.Contains("vat rate was 8, not 5", r.GetProperty("decisionNote").GetString());
        Assert.Contains("did not start", Text((await o.Ok("GET", "/settings/revisions")).GetProperty("missing")));

        // the owner decides again and sees which value is replaced
        await Refused(o, "POST", $"/settings/revisions/{plan}/approve", new { }, "vat rate is now 8, not 5");
        await Refused(o, "POST", $"/settings/revisions/{plan}/approve", new { acceptVersion = 0 }, "vat rate is now 8, not 5");
        await o.Ok("POST", $"/settings/revisions/{plan}/approve", new { acceptVersion = await Version(o) });
        Assert.Equal(6, Num(await Settings(o), "vatRate"));
        var change = (await Revision(o, plan)).GetProperty("changes").GetProperty("vatRate");
        Assert.Equal((5m, 8m, 6m), (Num(change, "askedFrom"), Num(change, "from"), Num(change, "to"))); // asked, present at the approval, used
        Assert.Contains("conflict", Text(await o.Ok("GET", "/team/audit?take=300")));
    }

    [DbFact]
    public async Task Planned_changes_follow_each_other_and_a_cancelled_one_stops_the_next()
    {
        var o = await app.Business();
        // 5, then 6, then 7: the second one counts on the first one
        Guid first = await Plan(o, new { vatRate = 6 }, 3), second = await Plan(o, new { vatRate = 7 }, 5);
        Assert.Equal((6m, 7m), (Num((await Revision(o, second)).GetProperty("changes").GetProperty("vatRate"), "from"), Num((await Revision(o, second)).GetProperty("changes").GetProperty("vatRate"), "to")));
        Assert.Equal(JsonValueKind.Null, (await Revision(o, second)).GetProperty("now").ValueKind);
        await ItIs(o, (second, 0), (first, 1));
        Assert.Equal(7, Num(await Settings(o), "vatRate"));
        Assert.Equal("applied", (await Revision(o, first)).GetProperty("status").GetString());

        // 7, then 8 (cancelled), then 9
        Guid third = await Plan(o, new { vatRate = 8 }, 3), fourth = await Plan(o, new { vatRate = 9 }, 5);
        await o.Ok("POST", $"/settings/revisions/{third}/cancel", new { });
        await ItIs(o, (fourth, 0));
        Assert.Equal(7, Num(await Settings(o), "vatRate"));
        Assert.Equal("conflict", (await Revision(o, fourth)).GetProperty("status").GetString());
        await o.Ok("POST", $"/settings/revisions/{fourth}/cancel", new { });

        // a request of a manager, and another change before the owner looks at it
        var manager = await app.Member(o, "manager");
        var asked = await Plan(manager, new { defaultServiceCharge = 50 }, 0, "Higher costs");
        await o.Ok("PUT", "/settings", Edit(await Settings(o), ("defaultServiceCharge", 40)));
        await Refused(o, "POST", $"/settings/revisions/{asked}/approve", new { }, "default service charge is now 40, not 0");
        Assert.Equal(40, Num(await Settings(o), "defaultServiceCharge"));

        // a planned change from before P03 can't switch the rules on, and it does not close the business
        var old = await Plan(o, new { mobile = "1" }, 3);
        await AppFixture.Sql(app.AdminDb, "UPDATE settings_revisions SET changes = '{\"autoRules\":{\"from\":false,\"to\":true}}' WHERE id = '" + old + "'");
        await ItIs(o, (old, 0));
        Assert.False((await Settings(o)).GetProperty("autoRules").GetBoolean());
        await Refused(o, "POST", $"/settings/revisions/{old}/approve", new { }, "in Service rules");
    }

    // ---------- section 5: opening balances and other people at the same moment (GAP-098) ----------

    private static async Task<object> Previewed(Client o, params object[] rows)
    {
        var p = await o.Ok("POST", "/opening/preview", new { date = "2026-01-01", rows });
        return new { date = "2026-01-01", rows, hash = p.GetProperty("hash").GetString() };
    }

    /// <summary>Starts all calls while the given lock is held, so that they meet inside their transactions, and then lets them go.</summary>
    private async Task<int[]> AtOnce(string lockSql, params Func<Task<int>>[] calls)
    {
        await using var c = new NpgsqlConnection(app.AdminDb);
        await c.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand(lockSql, c, tx)) await cmd.ExecuteNonQueryAsync();
        var running = new List<Task<int>>();
        foreach (var call in calls) { running.Add(call()); await Task.Delay(400); }
        await tx.CommitAsync();
        return await Task.WhenAll(running);
    }

    [DbFact]
    public async Task A_new_card_limit_and_an_opening_balance_at_the_same_moment_keep_the_debt()
    {
        foreach (var openingFirst in new[] { true, false })
        {
            var o = await app.Business();
            var card = await o.Create("/cash-books", new { name = "Card", type = "credit", creditLimit = 5000, openingBalance = 5000 });
            var save = await Previewed(o, new { type = "card", name = "Card", weOwe = 300, limit = 5000 });
            var body = Edit(await o.Ok("GET", $"/cash-books/{card}"), ("creditLimit", 9000));
            Func<Task<int>> opening = () => o.Status("POST", "/opening/save", save), limit = () => o.Status("PUT", $"/cash-books/{card}", body);
            var answers = await AtOnce($"SELECT 1 FROM cash_books WHERE id = '{card}' FOR UPDATE", openingFirst ? [opening, limit] : [limit, opening]);
            var debt = Num((await o.Ok("GET", "/cash-books/summary")).EnumerateArray().Single(b => Id(b) == card), "balance");
            var logged = (await o.Ok("GET", "/opening")).GetProperty("batches").GetArrayLength();
            // the later one sees the earlier one: the limit page has the old opening amount, or the preview is not right any more
            if (openingFirst) Assert.Equal((200, 400, 300m, 1), (answers[0], answers[1], debt, logged));
            else Assert.Equal((200, 400, 0m, 0), (answers[0], answers[1], debt, logged));
        }
    }

    [DbFact]
    public async Task The_same_new_name_and_an_archive_at_the_same_moment_give_one_clear_result()
    {
        var o = await app.Business();
        var save = await Previewed(o, new { type = "customer", name = "Twin", owesUs = 100 });
        var answers = await AtOnce("LOCK TABLE customers IN SHARE MODE", () => o.Status("POST", "/opening/save", save), () => o.Status("POST", "/customers", new { name = "Twin" }),
            () => o.Status("POST", "/quick-entry", new { date = Today, newCustomer = "Twin", application = "Typing", amount = 0, serviceCharge = 10, cusDiscount = 0, vatApplicable = false, vatInclusive = false, byAgent = false, agentCommission = 0, agentFee = 0, completeNow = true, paid = 0 }));
        Assert.Equal(new[] { 200, 400, 200 }, answers);
        Assert.Equal(110, Num(Assert.Single((await o.Ok("GET", "/reports/customers")).EnumerateArray().ToList()), "balance"));

        // archived while the list waits: nothing is saved
        var id = await o.Create("/customers", new { name = "Leaving" });
        var late = await Previewed(o, new { type = "customer", name = "Leaving", owesUs = 100 });
        answers = await AtOnce($"SELECT 1 FROM customers WHERE id = '{id}' FOR UPDATE", () => o.Status("POST", $"/customers/{id}/archive", new { archive = true, reason = "closed" }), () => o.Status("POST", "/opening/save", late));
        Assert.Equal(new[] { 200, 400 }, answers);
        Assert.Equal(1, (await o.Ok("GET", "/opening")).GetProperty("batches").GetArrayLength());

        // renamed after the preview
        var other = await o.Create("/agents", new { name = "Before" });
        var renamed = await Previewed(o, new { type = "agent", name = "Before", weOwe = 5 });
        await o.Ok("PUT", $"/agents/{other}", Edit(await o.Ok("GET", $"/agents/{other}"), ("name", "After")));
        await Refused(o, "POST", "/opening/save", renamed, "Nothing was saved");
    }

    [DbFact]
    public async Task A_correction_belongs_to_the_amount_on_the_screen()
    {
        var o = await app.Business();
        await o.Ok("POST", "/opening/save", await Previewed(o, new { type = "customer", name = "Customer", owesUs = 1000 }));
        var id = Id((await o.Ok("GET", "/customers"))[0]);
        object correct(decimal to, decimal? seen) => new { type = "customer", id, owesUs = to, reason = "Signed list was read wrong", seen = seen == null ? null : new { owesUs = seen, weOwe = 0, balance = 0, limit = 0 } };
        await Refused(o, "POST", "/opening/correct", correct(1200, null), "changed after you opened");
        var both = await Task.WhenAll(o.Status("POST", "/opening/correct", correct(1200, 1000)), o.Status("POST", "/opening/correct", correct(1500, 1000)));
        Assert.Equal(new[] { 200, 400 }, both.Order());
        Assert.Equal(2, (await o.Ok("GET", "/opening")).GetProperty("batches").GetArrayLength());
    }
}
