using System.Text.Json;
using System.Text.Json.Nodes;
using ProBookz.Infrastructure;

namespace ProBookz.Tests;

/// <summary>
/// The points of the independent P04 review on a real PostgreSQL: a decision needs the version the person saw (GAP-012, GAP-014), every way of changing an
/// approved entry, partly filled bulk rows (GAP-003) and the credit limit with entries that wait for approval. Made-up data only.
/// </summary>
[Collection("app")]
public class ReviewP04Tests(AppFixture app)
{
    private static readonly string Today = LedgerLoader.DubaiNow().ToString("yyyy-MM-dd");
    private const string NoVersion = "which version";
    private static decimal Num(JsonElement e, string k) => e.GetProperty(k).GetDecimal();
    private static string Str(JsonElement e, string k) => e.GetProperty(k).ToString();
    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();
    private static uint Version(JsonElement e) => e.GetProperty("rowVersion").GetUInt32();
    private static object Row(Guid? customer, decimal charge = 100, string app = "") => new { date = Today, customerId = customer, application = "Typing", applicationNo = app, serviceCharge = charge };
    private static object Edit(Guid customer, decimal charge) => new { date = Today, customerId = customer, application = "Typing", amount = 0, serviceCharge = charge, cusDiscount = 0, agentCommission = 0, agentFee = 0 };
    private static object Review(string step, IEnumerable<JsonElement> rows, string? reason = null) => new { step, rows = rows.Select(r => new { id = Id(r), version = Version(r) }), reason };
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
    private static async Task<JsonElement[]> Records(Client c) => (await c.Ok("GET", "/records")).EnumerateArray().OrderBy(r => Str(r, "txnNo")).ToArray();
    private static async Task<decimal> Owes(Client c, Guid customer) => Num(await c.Ok("GET", $"/reports/customers/{customer}/statement"), "balance");
    /// <summary>Everything a refused decision must leave alone: the rows, what every account says, and the audit log.</summary>
    private async Task<string> Books(Client c) => JsonSerializer.Serialize(await Records(c)) + await c.Ok("GET", $"/reports/finance-check?from={Today}&to={Today}")
        + await AppFixture.Sql(app.AdminDb, $"SELECT count(*) FROM audit_logs WHERE tenant_id = '{c.TenantId}'");

    private async Task<(Client Owner, Guid Customer, JsonElement[] Rows)> Waiting(int rows, string? twoPeople = null)
    {
        var owner = await app.Business();
        await Set(owner, ("approvals", true), ("twoPeople", twoPeople != null));
        var customer = await owner.Create("/customers", new { name = "Customer" });
        await owner.Ok("POST", "/bulk-entry", Enumerable.Range(1, rows).Select(i => Row(customer, 100, "A" + i)).ToArray());
        return (owner, customer, await Records(owner));
    }

    // ---------- section 7: a decision needs the version that was on the screen ----------

    [DbTheory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("reopen")]
    [InlineData("restore")]
    [InlineData("delete")]
    public async Task One_entry_is_never_decided_without_or_with_an_old_version(string step)
    {
        var (owner, customer, rows) = await Waiting(1);
        var path = "/records/" + Id(rows[0]);
        if (step == "reopen") await owner.Ok("POST", "/records/review", Review("manager", rows));
        if (step == "restore") await owner.Ok("POST", "/records/review", Review("reject", rows, "Entered twice"));
        var seen = (await Records(owner)).Single();
        var (method, route) = step == "delete" ? ("DELETE", path) : ("POST", $"{path}/{step}");
        var before = await Books(owner);
        foreach (var body in new object?[] { null, new { }, new { reason = "Wrong price" }, new { reason = "Wrong price", version = (uint?)null } })
        {
            var (status, answer) = await owner.Call(method, route, body);
            Assert.True(status == 400, $"{method} {route} without a version answered {status}: {answer}");
        }
        Assert.Contains(NoVersion, (await owner.Call(method, route, new { reason = "Wrong price" })).Body.ToString());
        await Refused(owner, method, route, new { reason = "Wrong price", version = Version(seen) - 1 }, "Someone else changed", 409);
        Assert.Equal(before, await Books(owner));

        // somebody writes a note on the entry after it was read: the old version is worth nothing, the new one is
        await owner.Ok("PUT", path + "/people", new { beneficiaryId = (Guid?)null, representativeId = (Guid?)null });
        await AppFixture.Sql(app.AdminDb, $"UPDATE records SET application_no = 'changed' WHERE id = '{Id(seen)}'");
        await Refused(owner, method, route, new { reason = "Wrong price", version = Version(seen) }, "Someone else changed", 409);
        await owner.Ok(method, route, new { reason = "Wrong price", version = Version((await Records(owner)).Single()) });
        _ = customer;
    }

    [DbFact]
    public async Task A_second_click_without_reading_again_never_gives_the_final_approval()
    {
        var (owner, _, rows) = await Waiting(1);
        var path = $"/records/{Id(rows[0])}/approve";
        // the same button twice: before, the first click was the first approval and the second one was the final approval
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => owner.Status("POST", path, new { version = Version(rows[0]) })));
        Assert.Equal([200, 409, 409, 409], answers.Order());
        Assert.Equal("manager_approved", Str((await Records(owner)).Single(), "status"));
        Assert.Equal(400, await owner.Status("POST", path));
        Assert.Equal("manager_approved", Str((await Records(owner)).Single(), "status"));
    }

    [DbFact]
    public async Task One_wrong_row_refuses_the_whole_batch_and_leaves_no_trace()
    {
        var (owner, customer, rows) = await Waiting(6, twoPeople: "on");
        var manager = await app.Member(owner, "manager");
        var cfo = await app.Member(owner, "cfo");
        object mixed(string step, params (JsonElement Row, uint? Version)[] list) => new { step, reason = "Wrong price", rows = list.Select(x => new { id = Id(x.Row), version = x.Version }) };
        (JsonElement, uint?) ok(JsonElement r) => (r, Version(r));

        // no version, an old version, a row of another business, the same row twice with two versions
        var before = await Books(owner);
        foreach (var step in new[] { "manager", "final", "reject", "reopen" }) await Refused(manager, "POST", "/records/review", mixed(step, ok(rows[0]), (rows[1], null)), NoVersion);
        await Refused(manager, "POST", "/records/review", mixed("manager", ok(rows[0]), (rows[1], Version(rows[1]) - 1), ok(rows[2])), "Someone else changed", 409);
        await Refused(manager, "POST", "/records/review", mixed("manager", ok(rows[0]), (rows[0], Version(rows[0]) - 1)), "Someone else changed", 409);
        var (_, _, foreign) = await Waiting(1);
        await Refused(manager, "POST", "/records/review", mixed("manager", ok(rows[0]), ok(foreign[0])), "was deleted");
        Assert.Equal(before, await Books(owner));

        // rows this person may not decide: final approval by a manager, and the second approval by who gave the first
        await manager.Ok("POST", "/records/review", Review("manager", rows[..2]));
        await cfo.Ok("POST", "/records/review", Review("manager", rows[2..4]));
        rows = await Records(owner);
        before = await Books(owner);
        await Refused(manager, "POST", "/records/review", Review("final", rows[..2]), "needs the owner or CFO");
        await Refused(cfo, "POST", "/records/review", Review("final", rows[..4]), "another person must give the final one"); // rows 3 and 4 are their own
        Assert.Equal(before, await Books(owner));
        await cfo.Ok("POST", "/records/review", Review("final", rows[..2]));
        rows = await Records(owner);
        before = await Books(owner);
        foreach (var step in new[] { "reject", "reopen" }) await Refused(manager, "POST", "/records/review", Review(step, rows[1..3], "Wrong price"), "Only the owner or CFO");
        Assert.Equal(before, await Books(owner));
        Assert.Equal(["cfo_approved", "cfo_approved", "manager_approved", "manager_approved", "pending", "pending"], rows.Select(r => Str(r, "status")));
        Assert.Equal(600, await Owes(owner, customer));
    }

    [DbFact]
    public async Task A_change_during_the_approval_wins_or_loses_as_a_whole()
    {
        var (owner, customer, rows) = await Waiting(20);
        for (var round = 0; round < 8; round++)
        {
            var target = Id(rows[round]);
            var approve = owner.Status("POST", "/records/review", Review("manager", rows));
            var change = owner.Status("PUT", "/records/" + target, Edit(customer, 500 + round));
            var (approved, changed) = (await approve, await change);
            var now = await Records(owner);
            Assert.Contains(approved, new[] { 200, 409 });
            Assert.Contains(changed, new[] { 200, 409 });
            // approved figures are always the figures that were sent; the changed row is never approved
            foreach (var (was, r) in rows.Zip(now))
                if (Str(r, "status") == "manager_approved") Assert.Equal(Num(was, "serviceCharge"), Num(r, "serviceCharge"));
            var count = now.Count(r => Str(r, "status") == "manager_approved");
            Assert.Equal(approved == 409 ? 0 : changed == 200 ? 19 : 20, count);
            var given = now.Where(r => Str(r, "status") != "pending").ToList();
            if (given.Count > 0) await owner.Ok("POST", "/records/review", Review("reopen", given, "Next round"));
            rows = await Records(owner);
        }
    }

    [DbFact]
    public async Task Cancelling_an_invoice_and_deciding_an_adjustment_need_the_version_too()
    {
        var owner = await app.Business();
        var customer = await owner.Create("/customers", new { name = "Customer" });
        object doc(decimal fee, Guid? line = null) => new { kind = "invoice", date = Today, customerId = customer, vatApplicable = false, lines = new[] { new { id = line, description = "Service", qty = 1, govFee = 0, serviceFee = fee, discount = 0 } } };
        var inv = "/invoices/" + await owner.Create("/invoices", doc(100));
        var seen = Version((await owner.Ok("GET", inv)).GetProperty("invoice"));
        await Refused(owner, "POST", inv + "/void", new { reason = "Wrong customer" }, NoVersion);
        await owner.Ok("PUT", inv, doc(300));
        await Refused(owner, "POST", inv + "/void", new { reason = "Wrong customer", version = seen }, "Someone else changed", 409);
        Assert.Equal(300, await Owes(owner, customer));
        await owner.Ok("POST", inv + "/void", new { reason = "Wrong customer", version = Version((await owner.Ok("GET", inv)).GetProperty("invoice")) });
        Assert.Equal(0, await Owes(owner, customer));

        var cash = await owner.Create("/cash-books", new { name = "Till", type = "debit" });
        foreach (var decision in new[] { "approve", "reject" })
        {
            var adj = await owner.Ok("POST", "/adjustments", new { date = Today, accountType = "cashBook", accountId = cash, amount = 50, category = "Other", reason = "Counted" });
            var path = $"/adjustments/{Id(adj)}/{decision}";
            await Refused(owner, "POST", path, new { }, NoVersion);
            await Refused(owner, "POST", path, new { version = Version(adj) - 1 }, "Someone else changed", 409);
            var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => owner.Status("POST", path, new { version = Version(adj) })));
            Assert.Single(answers, 200);
        }
    }

    // ---------- section 9: every way of changing an approved entry ----------

    [DbFact]
    public async Task An_approved_entry_keeps_its_figures_on_every_route()
    {
        var (owner, customer, rows) = await Waiting(1);
        var manager = await app.Member(owner, "manager");
        var other = await owner.Create("/customers", new { name = "Other" });
        object doc(decimal fee, Guid? line, string? reason = null) => new { kind = "invoice", date = Today, customerId = customer, vatApplicable = false, reason, lines = new[] { new { id = line, description = "Service", qty = 1, govFee = 0, serviceFee = fee, discount = 0 } } };
        var inv = "/invoices/" + await owner.Create("/invoices", doc(100, null));
        async Task<JsonElement> line() => (await owner.Ok("GET", inv)).GetProperty("records")[0];
        foreach (var step in new[] { "manager", "final" }) await owner.Ok("POST", "/records/review", Review(step, await Records(owner)));
        var (entry, work) = ("/records/" + Id(rows[0]), Id(await line()));
        var lineId = (await owner.Ok("GET", inv)).GetProperty("invoice").GetProperty("lines")[0].GetProperty("id").GetGuid();
        var before = await Books(owner);
        foreach (var c in new[] { manager, owner })
        {
            await Refused(c, "PUT", entry, Edit(customer, 1), "final approval");
            await Refused(c, "PUT", entry, Edit(other, 100), "final approval");
            await Refused(c, "PUT", "/records/" + work, Edit(customer, 1), "final approval");
            await Refused(c, "PUT", inv, doc(1, lineId, "Wrong price"), "final approval");
            await Refused(c, "POST", "/work-items/" + work, new { action = "save", agentCommission = 0, agentFee = 9 }, "final approval");
            await Refused(c, "DELETE", entry, new { reason = "Wrong price", version = Version((await Records(owner)).Single(r => Id(r) == Id(rows[0]))) }, "final approval");
            await Refused(c, "POST", entry + "/restore", new { version = Version((await Records(owner)).Single(r => Id(r) == Id(rows[0]))) }, "Only a rejected entry");
        }
        // bulk entry only adds: the same job again is a repeat and not a change, and a new row waits for its approvals
        await Refused(owner, "POST", "/bulk-entry/save", new { rows = new[] { Row(customer, 1, "A1") } }, "already saved");
        Assert.Equal(before, await Books(owner));
        await owner.Ok("POST", "/bulk-entry/save", new { rows = new[] { Row(customer, 1, "B1") } });
        Assert.Equal("pending", Str((await Records(owner)).Single(r => Str(r, "applicationNo") == "B1"), "status"));
    }

    [DbFact]
    public async Task Switching_approvals_off_and_on_never_leaves_a_name_under_changed_figures()
    {
        var (owner, customer, rows) = await Waiting(3);
        var manager = await app.Member(owner, "manager");
        var staff = await app.Member(owner, "staff");
        // who may switch: the owner or CFO; a manager can only ask
        foreach (var c in new[] { manager, staff })
        {
            var s = JsonNode.Parse((await owner.Ok("GET", "/settings")).GetRawText())!;
            s["approvals"] = false;
            Assert.Contains(await c.Status("PUT", "/settings", s), new[] { 400, 403 });
        }
        Assert.True((await owner.Ok("GET", "/settings")).GetProperty("approvals").GetBoolean());

        await owner.Ok("POST", "/records/review", Review("manager", rows));
        await owner.Ok("POST", "/records/review", Review("final", (await Records(owner))[..2]));
        var books = (await Records(owner)).Select(r => Str(r, "status") + Num(r, "custTotal")).ToArray();
        await Set(owner, ("approvals", false));
        Assert.Equal(books, (await Records(owner)).Select(r => Str(r, "status") + Num(r, "custTotal"))); // the switch itself changes no entry

        // while approvals are off everybody of the office may correct entries: 1 had both approvals, 3 the first one
        foreach (var i in new[] { 0, 2 }) await staff.Ok("PUT", "/records/" + Id(rows[i]), Edit(customer, 700));
        await Set(owner, ("approvals", true));
        async Task<string> names(int i) => (await AppFixture.Sql(app.AdminDb, $"SELECT concat(status, ' ', num_nonnulls(manager_approved_at, manager_approved_by, final_approved_at, final_approved_by)) FROM records WHERE id = '{Id(rows[i])}'"))!.ToString()!;
        Assert.Equal(["cfo_approved 0", "cfo_approved 4", "pending 0"], new[] { await names(0), await names(1), await names(2) });
        Assert.Equal(2L, await AppFixture.Sql(app.AdminDb, $"SELECT count(*) FROM audit_logs WHERE tenant_id = '{owner.TenantId}' AND action = 'approval_cancelled'"));
        await Refused(staff, "PUT", "/records/" + Id(rows[0]), Edit(customer, 1), "final approval"); // and it is locked again
    }

    // ---------- section 2: partly filled bulk rows ----------

    [DbTheory]
    [InlineData("customerId")]
    [InlineData("staffId")]
    [InlineData("agentId")]
    [InlineData("cashBookId")]
    [InlineData("beneficiaryId")]
    [InlineData("date")]
    [InlineData("applicationNo")]
    [InlineData("amount")]
    [InlineData("given")]
    [InlineData("customerId", true)]
    [InlineData("applicationNo", true)]
    public async Task A_bulk_row_with_one_field_comes_back_with_its_problem(string field, bool dayAndCustomer = false)
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var row = new JsonObject
        {
            [field] = field switch
            {
                "customerId" => customer, "staffId" => await c.Create("/staff", new { name = "Staff" }), "agentId" => await c.Create("/agents", new { name = "Agent" }),
                "cashBookId" => await c.Create("/cash-books", new { name = "Till", type = "debit" }), "beneficiaryId" => Guid.NewGuid(), "date" => Today, "amount" => 5, "given" => true, _ => "X1",
            },
        };
        // everything that a person fills first is there, but neither a service nor an amount: saving it would make an entry of 0.00
        if (dayAndCustomer) { row["date"] = Today; row["customerId"] = customer; }
        var body = new JsonObject { ["rows"] = new JsonArray(JsonSerializer.SerializeToNode(Row(customer, 100, "A1")), new JsonObject(), row, JsonSerializer.SerializeToNode(Row(customer, 100, "A2"))), ["name"] = "jobs.csv", ["original"] = "the file" };
        var preview = await c.Ok("POST", "/bulk-entry/preview", body);
        // the blank row 2 is skipped, the started row 3 is an error with its number
        Assert.Equal(["1 ok", "3 error", "4 ok"], preview.GetProperty("rows").EnumerateArray().Select(r => $"{r.GetProperty("row")} {Str(r, "state")}"));
        await Refused(c, "POST", "/bulk-entry/save", body, "Row 3: ");
        Assert.Empty(await Records(c));
        body["onlyGood"] = true;
        var saved = await c.Ok("POST", "/bulk-entry/save", body);
        Assert.Equal((2, 3), (saved.GetProperty("saved").GetInt32(), saved.GetProperty("rows").GetArrayLength()));
        var batch = await c.Ok("GET", "/bulk-entry/batches/" + Str(saved, "batchId"));
        Assert.Equal((3, 2, "error"), (batch.GetProperty("received").GetInt32(), batch.GetProperty("saved").GetInt32(), Str(batch.GetProperty("rows")[1], "state")));
        // the old call without a preview follows the same rule
        await Refused(c, "POST", "/bulk-entry", body["rows"], "Row 3: ");
        await Refused(c, "POST", "/bulk-entry/save", new { rows = new[] { new { }, new { } } }, "Nothing to save");
    }

    // ---------- section 4: the credit limit and entries that wait ----------

    [DbTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Waiting_entries_together_never_pass_the_credit_limit(bool hideUnapproved)
    {
        var owner = await app.Business();
        await Set(owner, ("approvals", true), ("hideUnapproved", hideUnapproved));
        var staff = await app.Member(owner, "staff");
        var customer = await owner.Create("/customers", new { name = "Customer", creditLimit = 1000, creditMode = "block" });
        // five people at the same moment, 300 each: a waiting entry uses the limit as soon as it is saved, also when reports count only approved ones
        var answers = await Task.WhenAll(Enumerable.Range(1, 5).Select(i => staff.Status("POST", "/bulk-entry", new[] { Row(customer, 300, "A" + i) })));
        Assert.Equal([200, 200, 200, 400, 400], answers.Order());
        await Refused(staff, "POST", "/bulk-entry", new[] { Row(customer, 101, "B1") }, "over the credit limit");
        await staff.Ok("POST", "/bulk-entry", new[] { Row(customer, 50, "B2") });
        var owes = async () => Num(await owner.Ok("GET", $"/customers/{customer}/credit?extra=0"), "owes");
        Assert.Equal(950, await owes());

        // the approvals add nothing to what was checked
        foreach (var step in new[] { "manager", "final" })
        {
            await owner.Ok("POST", "/records/review", Review(step, await Records(owner)));
            Assert.Equal(950, await owes());
        }
        await Refused(staff, "POST", "/bulk-entry", new[] { Row(customer, 51, "B3") }, "over the credit limit");
        // a rejected entry frees its part; when others used that part, it can't come back past the limit
        var first = (await Records(owner))[0];
        await owner.Ok("POST", "/records/review", Review("reject", [first], "Not ordered"));
        await staff.Ok("POST", "/bulk-entry", new[] { Row(customer, 300, "B4") });
        first = (await Records(owner)).Single(r => Id(r) == Id(first));
        await Refused(owner, "POST", $"/records/{Id(first)}/restore", new { version = Version(first) }, "over the credit limit");
        // neither can a waiting entry grow past it
        var waiting = (await Records(owner)).Single(r => Str(r, "applicationNo") == "B4");
        await Refused(staff, "PUT", "/records/" + Id(waiting), Edit(customer, 351), "over the credit limit");
        Assert.Equal(950, await owes());
    }
}
