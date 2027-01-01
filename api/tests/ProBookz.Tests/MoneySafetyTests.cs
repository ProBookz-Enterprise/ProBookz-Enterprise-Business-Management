using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProBookz.Infrastructure;

namespace ProBookz.Tests;

/// <summary>P03 on a real PostgreSQL: the same facts through every route, retries, two people at the same moment, corrections and dates. Made-up data only.</summary>
[Collection("app")]
public class MoneySafetyTests(AppFixture app)
{
    private static readonly string Today = LedgerLoader.DubaiNow().ToString("yyyy-MM-dd");
    private static string NewKey() => Guid.NewGuid().ToString("N");
    private static decimal Num(JsonElement e, string k) => e.GetProperty(k).GetDecimal();
    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();
    private static uint Version(JsonElement e) => e.GetProperty("rowVersion").GetUInt32();
    private static string Error(JsonElement e) => e.TryGetProperty("error", out var x) ? x.GetString()! : e.ToString();

    private static object Row(Guid customer, decimal amount = 0, decimal charge = 100, decimal discount = 0, Guid? book = null, Guid? agent = null, decimal commission = 0, decimal fee = 0, bool vat = false, string? date = null) =>
        new { date = date ?? Today, customerId = customer, application = "Service", amount, cashBookId = book, agentId = agent, cusDiscount = discount, serviceCharge = charge, agentCommission = commission, agentFee = fee, vat };
    private static object Doc(Guid customer, decimal gov = 0, decimal service = 100, decimal discount = 0, bool vat = true, string kind = "invoice", uint? version = null, Guid? line = null, string? date = null) =>
        new { kind, date = date ?? Today, customerId = customer, vatApplicable = vat, version, lines = new[] { new { id = line, description = "Service", qty = 1, govFee = gov, serviceFee = service, discount } } };
    private static object Edit(Guid customer, decimal amount = 0, decimal charge = 100, decimal discount = 0, decimal vat = 0, Guid? book = null, Guid? agent = null, uint? version = null) =>
        new { date = Today, customerId = customer, application = "Service", amount, serviceCharge = charge, cusDiscount = discount, vatAmount = vat, cashBookId = book, agentId = agent, agentCommission = 0, agentFee = 0, version };

    private static async Task Refused(Client c, string method, string path, object? body, string because, int status = 400)
    {
        var (s, b) = await c.Call(method, path, body);
        Assert.True(s == status && Error(b).Contains(because), $"{method} {path} answered {s}: {b}");
    }
    private static async Task<JsonElement> Balance(Client c, Guid customer) => (await c.Ok("GET", $"/reports/customers/{customer}/statement"));
    private static async Task<decimal> Owes(Client c, Guid customer) => Num(await Balance(c, customer), "balance");
    private static async Task<JsonElement[]> Records(Client c) => (await c.Ok("GET", "/records")).EnumerateArray().ToArray();
    private static async Task<int> Count(Client c, string path) => (await c.Ok("GET", path)).GetArrayLength();
    private static async Task Approvals(Client c)
    {
        var s = System.Text.Json.Nodes.JsonNode.Parse((await c.Ok("GET", "/settings")).GetRawText())!;
        s["approvals"] = true;
        await c.Ok("PUT", "/settings", s);
    }

    // ---------- W01, W02, W05: the same facts give the same numbers ----------

    [DbFact]
    public async Task Same_facts_through_every_route_give_the_same_effects()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var books = new Dictionary<string, Guid>
        {
            ["own"] = await c.Create("/cash-books", new { name = "Bank", type = "debit" }),
            ["customer"] = await c.Create("/cash-books", new { name = "Customer card", type = "debit", isCustomerCard = true }),
            ["agent"] = await c.Create("/cash-books", new { name = "Agent card", type = "debit", isServiceAgentCard = true }),
        };
        foreach (var settlement in new[] { "deducted", "deferred" })
        {
            var agent = await c.Create("/agents", new { name = "Agent " + settlement, commissionSettlement = settlement });
            foreach (var (kind, book) in books)
            {
                await c.Ok("POST", "/bulk-entry", new[] { Row(customer, 1000, 100, 10, book, agent, 30, 5, vat: true) });
                await c.Ok("POST", "/quick-entry", new { date = Today, customerId = customer, application = "Quick", amount = 1000, serviceCharge = 100, cusDiscount = 10, vatApplicable = true, vatInclusive = false,
                    byAgent = true, agentId = agent, cashBookId = book, agentCommission = 30, agentFee = 5, completeNow = true, paid = 0 });
                var inv = await c.Create("/invoices", Doc(customer, 1000, 100, 10));
                var line = Id((await c.Ok("GET", "/invoices/" + inv)).GetProperty("records")[0]);
                await c.Ok("POST", "/work-items/" + line, new { agentId = agent, cashBookId = book, agentCommission = 30, agentFee = 5, action = "complete" });
                await c.Ok("POST", "/quick-entry", new { date = Today, customerId = customer, application = "With VAT", amount = 1000, serviceCharge = 105, cusDiscount = 10.5, vatApplicable = true, vatInclusive = true,
                    byAgent = true, agentId = agent, cashBookId = book, agentCommission = 30, agentFee = 5, completeNow = true, paid = 0 });

                var ids = (await Records(c)).Where(r => r.GetProperty("cashBookId").GetGuid() == book && r.GetProperty("agentId").GetGuid() == agent).Select(Id).ToHashSet();
                var effects = (await c.Ok("GET", "/reports/finance-check")).GetProperty("entries").EnumerateArray().Where(e => ids.Contains(Id(e))).Select(e => e.GetProperty("effect").ToString()).ToList();
                Assert.Equal(4, effects.Count);
                Assert.True(effects.Distinct().Count() == 1, $"{settlement}, {kind}: {string.Join("\n", effects)}");
            }
        }
        var check = await c.Ok("GET", "/reports/finance-check");
        foreach (var a in check.GetProperty("accounts").EnumerateArray()) Assert.Equal(0, Num(a, "difference"));
    }

    [DbFact]
    public async Task Wrong_amounts_are_refused_on_every_route()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var card = await c.Create("/cash-books", new { name = "Agent card", type = "debit", isServiceAgentCard = true });
        await Refused(c, "POST", "/bulk-entry", new[] { Row(customer), Row(customer, amount: -5) }, "Row 2: The government fee can't be negative");
        await Refused(c, "POST", "/bulk-entry", new[] { Row(customer, commission: -5) }, "agent commission can't be negative");
        await Refused(c, "POST", "/bulk-entry", new[] { Row(customer, charge: 10, discount: 30, vat: true) }, "VAT would be negative");
        await Refused(c, "POST", "/bulk-entry", new[] { Row(customer, amount: 100, book: card) }, "Choose the agent");
        await Refused(c, "POST", "/quick-entry", new { date = Today, customerId = customer, application = "x", amount = 1, serviceCharge = 1, agentFee = -1 }, "agent fee can't be negative");
        Assert.Empty(await Records(c)); // nothing of a refused file is saved
        Assert.Equal(0, await Count(c, "/invoices"));

        await c.Ok("POST", "/bulk-entry", new[] { Row(customer, charge: 10, discount: 30) }); // without VAT: known from the customer's own files
        var id = Id((await Records(c)).Single());
        await Refused(c, "PUT", "/records/" + id, Edit(customer, vat: -1), "VAT would be negative");
        await Refused(c, "PUT", "/records/" + id, Edit(customer, charge: -1), "service charge can't be negative");
        await Refused(c, "PUT", "/records/" + id, Edit(customer, amount: 100, book: card), "Choose the agent");
        Assert.Equal(-20, await Owes(c, customer));
    }

    [DbFact]
    public async Task Old_wrong_rows_can_still_be_approved_and_corrected()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        await Approvals(c);
        await c.Ok("POST", "/bulk-entry", new[] { Row(customer) });
        var id = Id((await Records(c)).Single());
        await AppFixture.Sql(app.AdminDb, $"UPDATE records SET cus_discount = 120, vat_amount = -1 WHERE id = '{id}'"); // as P02 allowed
        await c.Ok("POST", $"/records/{id}/approve", await c.Seen($"/records/{id}/approve"));
        await c.Ok("PUT", "/records/" + id, Edit(customer, charge: 110, discount: 120, vat: -1));
        await c.Ok("PUT", "/records/" + id, Edit(customer, charge: 120, discount: 20, vat: 5));
        Assert.Equal(105, await Owes(c, customer));
    }

    [DbFact]
    public async Task A_used_cash_book_keeps_its_type()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var book = await c.Create("/cash-books", new { name = "Bank", type = "debit" });
        await c.Ok("PUT", "/cash-books/" + book, new { name = "Bank", type = "debit", isCustomerCard = true }); // not used yet
        await c.Ok("PUT", "/cash-books/" + book, new { name = "Bank", type = "debit" });
        await c.Ok("POST", "/bulk-entry", new[] { Row(customer, 500, book: book) });
        await Refused(c, "PUT", "/cash-books/" + book, new { name = "Bank", type = "debit", isCustomerCard = true }, "already has transactions");
        await Refused(c, "PUT", "/cash-books/" + book, new { name = "Bank", type = "loan" }, "already has transactions");
        await c.Ok("PUT", "/cash-books/" + book, new { name = "Main bank", type = "debit" });
        Assert.Equal(600, await Owes(c, customer));
    }

    // ---------- W04: retries ----------

    [DbFact]
    public async Task The_same_key_saves_once()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var book = await c.Create("/cash-books", new { name = "Bank", type = "debit" });
        var pay = new { fromType = "customer", fromId = customer, toType = "cashBook", toId = book, amount = 50, date = Today };
        foreach (var (path, body, list) in new (string, object, string)[] { ("/bulk-entry", new[] { Row(customer) }, "/records"), ("/invoices", Doc(customer), "/invoices"), ("/payments", pay, "/payments") })
        {
            var key = NewKey();
            var before = await Count(c, list);
            var first = await c.Call("POST", path, body, key);
            var again = await c.Call("POST", path, body, key);
            Assert.Equal((200, first.Body.ToString()), (again.Status, again.Body.ToString()));
            Assert.Equal(before + 1, await Count(c, list));
            await c.Ok("POST", path, body); // without a key, or with a new one, it is a new entry
            Assert.Equal(200, (await c.Call("POST", path, body, NewKey())).Status);
            Assert.Equal(before + 3, await Count(c, list));
        }
    }

    [DbFact]
    public async Task Ten_clicks_at_the_same_moment_save_once()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var key = NewKey();
        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => c.Call("POST", "/invoices", Doc(customer), key)));
        Assert.All(answers, a => Assert.Equal(200, a.Status));
        Assert.Single(answers.Select(a => Id(a.Body)).Distinct());
        Assert.Equal(1, await Count(c, "/invoices"));
        Assert.Equal(105, await Owes(c, customer));
    }

    [DbFact]
    public async Task A_key_belongs_to_one_request_one_person_and_one_business()
    {
        var c = await app.Business();
        var staff = await app.Member(c, "staff");
        var other = await app.Business("Other");
        Guid customer = await c.Create("/customers", new { name = "Customer" }), foreign = await other.Create("/customers", new { name = "Foreign" });
        var key = NewKey();
        Assert.Equal(200, (await c.Call("POST", "/bulk-entry", new[] { Row(customer) }, key)).Status);
        Assert.Equal(409, (await c.Call("POST", "/bulk-entry", new[] { Row(customer, charge: 101) }, key)).Status);
        Assert.Equal(409, (await staff.Call("POST", "/bulk-entry", new[] { Row(customer) }, key)).Status);
        Assert.Equal(400, (await c.Call("POST", "/bulk-entry", new[] { Row(customer) }, "short")).Status);
        Assert.Equal(200, (await other.Call("POST", "/bulk-entry", new[] { Row(foreign) }, key)).Status);
        Assert.Single(await Records(c));
        Assert.Single(await Records(other));
        await using var db = AppFixture.Context(app.AppDb, other.TenantId);
        Assert.Equal(1L, await db.SavedRequests.IgnoreQueryFilters().LongCountAsync()); // PostgreSQL itself hides the other business
        Assert.DoesNotContain(key, await c.Text("/data/export"));
    }

    [DbFact]
    public async Task A_refused_request_leaves_no_key_and_no_data()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer", onHold = true });
        var key = NewKey();
        Assert.Equal(400, (await c.Call("POST", "/invoices", Doc(customer), key)).Status);
        await c.Ok("PUT", "/customers/" + customer, new { name = "Customer", onHold = false });
        Assert.Equal(200, (await c.Call("POST", "/invoices", Doc(customer), key)).Status); // the same request works after the reason is gone
        Assert.Equal("INV-00001", (await c.Ok("GET", "/invoices"))[0].GetProperty("no").GetString()); // and no number was lost
    }

    // ---------- W04: two people ----------

    [DbFact]
    public async Task A_quotation_gives_one_invoice_even_at_the_same_moment()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var quote = await c.Create("/invoices", Doc(customer, kind: "quotation"));
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => c.Call("POST", $"/invoices/{quote}/convert")));
        Assert.Equal((1, 5), (answers.Count(a => a.Status == 200), answers.Count(a => a.Status == 400)));
        Assert.Equal(1, await Count(c, "/invoices"));
        Assert.Equal(105, await Owes(c, customer));
        var invoice = answers.Single(a => a.Status == 200).Body;
        Assert.Equal(quote, invoice.GetProperty("fromQuoteId").GetGuid());
        Assert.Equal(Id(invoice), (await c.Ok("GET", "/invoices/" + quote)).GetProperty("invoice").GetProperty("convertedToId").GetGuid());

        // the database refuses a second one also without the application
        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => AppFixture.Sql(app.AdminDb,
            $"UPDATE invoices SET quote_claim_id = '{quote}' WHERE id = '{quote}'"));
        Assert.Equal("ix_invoices_one_per_quotation", ex.ConstraintName);
    }

    [DbFact]
    public async Task An_old_page_cannot_overwrite_a_newer_change()
    {
        var c = await app.Business();
        await Approvals(c);
        var customer = await c.Create("/customers", new { name = "Customer" });
        await c.Ok("POST", "/bulk-entry", new[] { Row(customer) });
        var seen = (await Records(c)).Single(); var path = "/records/" + Id(seen);
        await c.Ok("PUT", path, Edit(customer, charge: 200, version: Version(seen)));
        const string changed = "Someone else changed this record";
        await Refused(c, "PUT", path, Edit(customer, charge: 300, version: Version(seen)), changed, 409);
        await Refused(c, "POST", path + "/approve", new { version = Version(seen) }, changed, 409); // approving figures that are gone
        await Refused(c, "POST", path + "/reject", new { reason = "Wrong price", version = Version(seen) }, changed, 409);
        await c.Ok("POST", path + "/approve", new { version = Version((await Records(c)).Single()) });
        Assert.Equal(200, await Owes(c, customer));

        var inv = await c.Create("/invoices", Doc(customer));
        var page = (await c.Ok("GET", "/invoices/" + inv)).GetProperty("invoice");
        var line = Id(page.GetProperty("lines")[0]);
        await c.Ok("PUT", "/invoices/" + inv, Doc(customer, service: 150, version: Version(page), line: line));
        await Refused(c, "PUT", "/invoices/" + inv, Doc(customer, service: 170, version: Version(page), line: line), changed, 409);
        Assert.Equal(1, (await c.Ok("GET", "/invoices/" + inv)).GetProperty("invoice").GetProperty("revision").GetInt32());

        var book = await c.Create("/cash-books", new { name = "Bank", type = "debit" });
        object pay(decimal amount, uint? version = null, decimal applied = 0) => new { fromType = "customer", fromId = customer, toType = "cashBook", toId = book, amount, date = Today, version, allocations = new[] { new { targetId = inv, amount = applied } } };
        var p = await c.Ok("POST", "/payments", pay(50));
        await c.Ok("PUT", "/payments/" + Id(p), pay(50, Version(p), 10)); // only the applied bill changes: still a new version
        await Refused(c, "PUT", "/payments/" + Id(p), pay(60, Version(p)), changed, 409);
    }

    [DbFact]
    public async Task Two_changes_at_the_same_moment_do_not_mix()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        await c.Ok("POST", "/bulk-entry", new[] { Row(customer) });
        Guid id = Id((await Records(c)).Single());
        await using AppDbContext a = AppFixture.Context(app.AppDb, c.TenantId), b = AppFixture.Context(app.AppDb, c.TenantId);
        (await a.Records.SingleAsync(r => r.Id == id)).ServiceCharge = 200;
        (await b.Records.SingleAsync(r => r.Id == id)).CusDiscount = 20;
        await a.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
        Assert.Equal(200, await Owes(c, customer));
    }

    [DbFact]
    public async Task Two_payments_at_the_same_moment_never_overpay_one_invoice()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var book = await c.Create("/cash-books", new { name = "Bank", type = "debit" });
        var inv = await c.Create("/invoices", Doc(customer, vat: false));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => c.Ok("POST", $"/invoices/{inv}/payments", new { amount = 60, into = book })));
        var allocated = (decimal)(await AppFixture.Sql(app.AdminDb, $"SELECT sum(amount) FROM payment_allocations WHERE target_id = '{inv}'"))!;
        Assert.Equal((100m, -140m), (allocated, await Owes(c, customer))); // the rest is the customer's advance
    }

    // ---------- credit limit ----------

    [DbFact]
    public async Task The_credit_limit_holds_on_every_route()
    {
        var c = await app.Business();
        object cust(decimal? limit) => new { name = "Customer", creditLimit = limit, creditMode = "block" };
        var customer = await c.Create("/customers", cust(300));
        const string over = "over the credit limit";
        await c.Ok("POST", "/bulk-entry", new[] { Row(customer), Row(customer) });
        await Refused(c, "POST", "/bulk-entry", new[] { Row(customer, charge: 60), Row(customer, charge: 60) }, over); // each alone would fit
        await Refused(c, "POST", "/invoices", Doc(customer, service: 200), over);
        var row = Id((await Records(c))[0]);
        await Refused(c, "PUT", "/records/" + row, Edit(customer, charge: 250), over);
        await c.Ok("PUT", "/records/" + row, Edit(customer, charge: 150));
        await c.Ok("POST", $"/records/{row}/reject", await c.Seen($"/records/{row}/reject", new { reason = "Wrong price" }));
        var inv = await c.Create("/invoices", Doc(customer, service: 100, vat: false));
        await Refused(c, "PUT", "/invoices/" + inv, Doc(customer, service: 250, vat: false), over);
        await Refused(c, "POST", $"/records/{row}/restore", await c.Seen($"/records/{row}/restore"), over);
        await c.Ok("PUT", "/customers/" + customer, cust(50)); // a lower limit does not stop a correction that lowers the debt
        await c.Ok("PUT", "/invoices/" + inv, Doc(customer, service: 90, vat: false));
        await c.Ok("POST", "/bulk-entry", new[] { Row(customer, charge: 0, discount: 10) }); // nor a discount
        Assert.Equal(180, await Owes(c, customer));

        // the last part of the limit can't be used twice
        await c.Ok("PUT", "/customers/" + customer, cust(280));
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => c.Status("POST", "/bulk-entry", new[] { Row(customer) })));
        Assert.Equal(1, answers.Count(s => s == 200));
        Assert.Equal(280, await Owes(c, customer));
    }

    [DbFact]
    public async Task A_fee_on_the_customers_own_card_does_not_use_the_limit()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer", creditLimit = 200, creditMode = "block" });
        var card = await c.Create("/cash-books", new { name = "Customer card", type = "debit", isCustomerCard = true });
        var own = await c.Create("/cash-books", new { name = "Bank", type = "debit" });
        await c.Ok("POST", "/quick-entry", new { date = Today, customerId = customer, application = "x", amount = 5000, serviceCharge = 100, cashBookId = card, completeNow = true });
        var line = Id((await Records(c)).Single());
        await Refused(c, "POST", "/work-items/" + line, new { cashBookId = own, action = "save" }, "over the credit limit"); // now we would pay the fee for the customer
        Assert.Equal(100, await Owes(c, customer));
    }

    // ---------- W03: VAT and documents ----------

    [DbFact]
    public async Task An_issued_invoice_keeps_its_vat_rate_and_customer_details()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Old name", vatTrn = "TRN-OLD", address = "Old street" });
        var inv = await c.Create("/invoices", Doc(customer));
        var quote = await c.Create("/invoices", Doc(customer, kind: "quotation"));
        await AppFixture.Sql(app.AdminDb, $"UPDATE settings SET vat_rate = 10 WHERE tenant_id = '{c.TenantId}'");
        await c.Ok("PUT", "/customers/" + customer, new { name = "New name", vatTrn = "TRN-NEW", address = "New street" });

        await c.Ok("PUT", "/invoices/" + inv, Doc(customer, service: 200));
        var page = await c.Ok("GET", "/invoices/" + inv);
        Assert.Equal((5m, 210m), (Num(page.GetProperty("invoice"), "vatRate"), Num(page.GetProperty("invoice"), "total")));
        Assert.Equal(("Old name", "TRN-OLD"), (page.GetProperty("billTo").GetProperty("name").GetString(), page.GetProperty("billTo").GetProperty("vatTrn").GetString()));

        // a new invoice, also one made from an old quotation, uses today's rate and details
        // ...and because the total is not the one the customer accepted, somebody has to confirm it
        await Refused(c, "POST", $"/invoices/{quote}/convert", null, "the invoice would be 110.00");
        Assert.Equal(1, await Count(c, "/invoices"));
        var made = await c.Ok("POST", $"/invoices/{quote}/convert", new { acceptTotal = 110 });
        Assert.Equal((110m, "New name"), (Num(made, "total"), made.GetProperty("billToName").GetString()));

        // a document from before P03 has no saved details and shows the present ones, as it did
        await AppFixture.Sql(app.AdminDb, $"UPDATE invoices SET bill_to_name = '', bill_to_trn = '' WHERE id = '{inv}'");
        Assert.Equal("New name", (await c.Ok("GET", "/invoices/" + inv)).GetProperty("billTo").GetProperty("name").GetString());

        // another customer: that customer's details
        var second = await c.Create("/customers", new { name = "Second" });
        await c.Ok("PUT", "/invoices/" + inv, Doc(second));
        Assert.Equal("Second", (await c.Ok("GET", "/invoices/" + inv)).GetProperty("billTo").GetProperty("name").GetString());
    }

    [DbFact]
    public async Task The_total_is_made_from_the_saved_quantity()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var inv = await c.Create("/invoices", new { kind = "invoice", date = Today, customerId = customer, vatApplicable = false, lines = new[] { new { description = "x", qty = 1.337, govFee = 0, serviceFee = 1000, discount = 0 } } });
        var page = (await c.Ok("GET", "/invoices/" + inv)).GetProperty("invoice");
        Assert.Equal((1.34m, 1340m), (Num(page.GetProperty("lines")[0], "qty"), Num(page, "total")));
    }

    // ---------- W04, W06: corrections and dates ----------

    [DbFact]
    public async Task Reject_restore_void_and_reversal_undo_exactly_what_was_posted()
    {
        var c = await app.Business();
        await Approvals(c);
        var customer = await c.Create("/customers", new { name = "Customer" });
        var book = await c.Create("/cash-books", new { name = "Bank", type = "debit" });
        async Task<string> Books() { var r = await c.Ok("GET", "/reports/finance-check"); return r.GetProperty("accounts") + " " + r.GetProperty("outputVat"); }
        async Task<decimal> Bank() => Num(await c.Ok("GET", $"/cash-books/{book}/statement"), "closing");
        var empty = await Books();

        await c.Ok("POST", "/bulk-entry", new[] { Row(customer, 1000, 100, 10, book, vat: true) });
        var path = "/records/" + Id((await Records(c)).Single());
        var posted = await Books();
        Assert.Equal((1094.5m, -1000m), (await Owes(c, customer), await Bank()));
        await c.Ok("POST", path + "/reject", await c.Seen(path + "/reject", new { reason = "Wrong customer" }));
        Assert.Equal(empty, await Books());
        await Refused(c, "POST", path + "/reject", await c.Seen(path + "/reject", new { reason = "again" }), "already rejected");
        await Refused(c, "POST", path + "/approve", await c.Seen(path + "/approve"), "Nothing to approve");
        var rejected = (await Records(c)).Single(); // the evidence stays
        Assert.Equal(("Wrong customer", 1000m), (rejected.GetProperty("rejectReason").GetString(), Num(rejected, "amount")));
        Assert.NotEqual(JsonValueKind.Null, rejected.GetProperty("rejectedAt").ValueKind);
        await c.Ok("POST", path + "/restore", await c.Seen(path + "/restore"));
        Assert.Equal(posted, await Books());
        await Refused(c, "POST", path + "/restore", await c.Seen(path + "/restore"), "Only a rejected entry");

        var inv = await c.Create("/invoices", Doc(customer, 500));
        await c.Ok("POST", $"/invoices/{inv}/void", await c.Seen($"/invoices/{inv}/void", new { reason = "Wrong customer" }));
        Assert.Equal(posted, await Books());
        await Refused(c, "POST", $"/invoices/{inv}/void", await c.Seen($"/invoices/{inv}/void"), "Already cancelled");
        Assert.Equal(605m, Num((await c.Ok("GET", "/invoices/" + inv)).GetProperty("invoice"), "total")); // the document can still be opened

        // an adjustment counts only after the approval, and is taken back with an opposite one
        foreach (var amount in new[] { 75, -75 })
        {
            var a = await c.Create("/adjustments", new { date = Today, accountType = "cashBook", accountId = book, amount, category = "Other", reason = "Test" });
            var before = await Bank();
            await c.Ok("POST", $"/adjustments/{a}/approve", await c.Seen($"/adjustments/{a}/approve", new { }));
            Assert.Equal(before + amount, await Bank());
            await Refused(c, "POST", $"/adjustments/{a}/approve", await c.Seen($"/adjustments/{a}/approve", new { }), "Already decided");
        }
        Assert.Equal(-1000m, await Bank());
    }

    [DbFact]
    public async Task Work_and_approval_have_their_own_dates()
    {
        var c = await app.Business();
        await Approvals(c);
        var customer = await c.Create("/customers", new { name = "Customer" });
        var now = LedgerLoader.DubaiNow();
        string day(int back) => now.AddDays(-back).ToString("yyyy-MM-dd");
        var inv = await c.Create("/invoices", Doc(customer, date: day(40)));
        var path = "/work-items/" + Id((await c.Ok("GET", "/invoices/" + inv)).GetProperty("records")[0]);
        object work(string action, string? on = null) => new { action, completedOn = on };
        await Refused(c, "POST", path, work("complete", day(-1)), "in the future");
        await c.Ok("POST", path, work("complete", day(5)));
        Assert.Equal(day(5), (await c.Ok("POST", path, work("complete"))).GetProperty("completedOn").GetString()); // a second click does not move the date
        foreach (var _ in new[] { 1, 2 }) await c.Ok("POST", "/records/" + path[12..] + "/approve", await c.Seen("/records/" + path[12..] + "/approve"));

        var old = await c.Ok("GET", $"/reports/finance-check?from={day(40)}&to={day(20)}"); // the cutoff is before the work
        Assert.Equal((100m, 0m, 0m, 100m), (Num(old.GetProperty("income"), "byEntryDate"), Num(old.GetProperty("income"), "byEntryDateAtCutoff"), Num(old.GetProperty("income"), "byCompletionDate"), Num(old.GetProperty("income"), "notFinishedAtCutoff")));
        Assert.Equal(["final approval", "manager approval", "saved", "work finished"], old.GetProperty("lateChanges").EnumerateArray().Select(x => x.GetProperty("what").GetString()!).Order());
        var later = await c.Ok("GET", $"/reports/finance-check?from={day(19)}&to={Today}");
        Assert.Equal((0m, 100m), (Num(later.GetProperty("income"), "byEntryDate"), Num(later.GetProperty("income"), "byCompletionDate")));

        await c.Ok("POST", "/records/" + path[12..] + "/reject", await c.Seen("/records/" + path[12..] + "/reject", new { reason = "Wrong price" }));
        await Refused(c, "POST", path, work("reopen"), "was rejected");
    }

    [DbFact]
    public async Task Approving_together_writes_who_and_when()
    {
        var c = await app.Business();
        await Approvals(c);
        var customer = await c.Create("/customers", new { name = "Customer" });
        await c.Ok("POST", "/bulk-entry", new[] { Row(customer), Row(customer) });
        foreach (var step in new[] { "manager", "final" }) await c.Ok("POST", "/records/review", new { step, rows = (await Records(c)).Select(r => new { id = Id(r), version = Version(r) }) });
        await using var db = AppFixture.Context(app.AppDb, c.TenantId);
        foreach (var r in await db.Records.ToListAsync())
            Assert.Equal((c.UserId, c.UserId, true, true), (r.ManagerApprovedBy, r.FinalApprovedBy, r.ManagerApprovedAt != null, r.FinalApprovedAt != null));
    }

    [DbFact]
    public async Task A_backup_keeps_the_new_fields_and_the_numbers()
    {
        var c = await app.Business();
        await Approvals(c);
        var customer = await c.Create("/customers", new { name = "Customer" });
        await c.Ok("POST", $"/invoices/{await c.Create("/invoices", Doc(customer, kind: "quotation"))}/convert");
        await c.Ok("POST", "/records/review", new { step = "manager", rows = (await Records(c)).Select(r => new { id = Id(r), version = Version(r) }) });
        var backup = await c.Text("/data/export");
        Assert.DoesNotContain("rowVersion", backup);
        var fresh = await app.Business("Fresh");
        await fresh.Ok("POST", "/data/import", backup);
        await using var db = AppFixture.Context(app.AppDb, fresh.TenantId);
        var inv = await db.Invoices.SingleAsync(i => i.Kind == "invoice");
        var rec = await db.Records.SingleAsync();
        Assert.Equal((inv.FromQuoteId, "Customer"), (inv.QuoteClaimId, inv.BillToName));
        Assert.True(rec is { ManagerApprovedAt: not null, ManagerApprovedBy: null });
        Assert.Equal(105, await Owes(fresh, (await db.Customers.SingleAsync()).Id));
    }
}
