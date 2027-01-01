using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProBookz.Api.Common;
using ProBookz.Infrastructure;

namespace ProBookz.Tests;

/// <summary>The points of the independent P03 review on a real PostgreSQL: limits of the save-once key, details on an issued invoice, looking back at an old date. Made-up data only.</summary>
[Collection("app")]
public class ReviewP03Tests(AppFixture app)
{
    private static readonly string Today = LedgerLoader.DubaiNow().ToString("yyyy-MM-dd");
    private static string NewKey() => Guid.NewGuid().ToString("N");
    private static decimal Num(JsonElement e, string k) => e.GetProperty(k).GetDecimal();
    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();
    private static object Row(Guid customer) => new { date = Today, customerId = customer, application = "Service", amount = 0, cusDiscount = 0, serviceCharge = 100, agentCommission = 0, agentFee = 0, vat = false };
    private static object Doc(Guid customer, params decimal[] services) =>
        new { kind = "invoice", date = Today, customerId = customer, vatApplicable = true, lines = services.Select(s => new { description = "Service", qty = 1, govFee = 0, serviceFee = s, discount = 0 }) };
    private static async Task<int> Count(Client c, string path) => (await c.Ok("GET", path)).GetArrayLength();
    private static async Task<decimal> Owes(Client c, Guid customer) => Num(await c.Ok("GET", $"/reports/customers/{customer}/statement"), "balance");

    // ---------- finding 1: the save-once key ----------

    [DbFact]
    public async Task Without_a_key_a_repeat_is_a_second_entry()
    {
        // a limit, not a wish: the server can't know if the same row twice is a mistake or real work
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        foreach (var _ in new[] { 1, 2 }) Assert.Equal(200, (await c.Call("POST", "/bulk-entry", new[] { Row(customer) })).Status);
        Assert.Equal(2, await Count(c, "/records"));
        await using var db = AppFixture.Context(app.AppDb, c.TenantId);
        Assert.Equal(0, await db.SavedRequests.CountAsync());
    }

    [DbFact]
    public async Task A_key_protects_for_30_days_and_not_longer()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var key = NewKey();
        async Task<int> send() => (await c.Call("POST", "/bulk-entry", new[] { Row(customer) }, key)).Status;
        Task age(int days) => AppFixture.Sql(app.AdminDb, $"UPDATE saved_requests SET created_at = now() - interval '{days} days' WHERE tenant_id = '{c.TenantId}' AND key = '{key}'");
        Assert.Equal(200, await send());
        await age(29);
        Assert.Equal((200, 1), (await send(), await Count(c, "/records")));
        await age(31);
        Assert.Equal((200, 2), (await send(), await Count(c, "/records"))); // the limit: after 30 days it is a new entry
    }

    [DbFact]
    public async Task A_repeat_needs_the_same_access_as_the_first_request()
    {
        var owner = await app.Business();
        var customer = await owner.Create("/customers", new { name = "Customer" });
        var person = await app.Member(owner, "manager");
        var member = (await owner.Ok("GET", "/team")).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("userId").GetGuid() == person.UserId);
        Task access(string role, bool active = true) => owner.Ok("PUT", "/team/members/" + Id(member), new { role, active });
        var inv = await owner.Create("/invoices", Doc(customer, 100));
        var (managerOnly, forBoth) = (NewKey(), NewKey());
        var cancel = await person.Seen($"/invoices/{inv}/void", new { reason = "Wrong customer" });
        Assert.Equal(204, (await person.Call("POST", $"/invoices/{inv}/void", cancel, managerOnly)).Status);
        Assert.Equal(200, (await person.Call("POST", "/bulk-entry", new[] { Row(customer) }, forBoth)).Status);

        await access("staff");
        Assert.Equal(403, (await person.Call("POST", $"/invoices/{inv}/void", cancel, managerOnly)).Status);
        // allowed to both roles, but the stored answer was made for a manager
        var (status, body) = await person.Call("POST", "/bulk-entry", new[] { Row(customer) }, forBoth);
        Assert.Equal((409, "access_changed"), (status, body.TryGetProperty("code", out var code) ? code.GetString() : ""));
        Assert.Equal(1, await Count(owner, "/records"));

        await access("manager");
        Assert.Equal(200, (await person.Call("POST", "/bulk-entry", new[] { Row(customer) }, forBoth)).Status);
        await access("manager", active: false);
        Assert.Equal(403, (await person.Call("POST", "/bulk-entry", new[] { Row(customer) }, forBoth)).Status);
        Assert.Equal(1, await Count(owner, "/records"));
    }

    [DbFact]
    public async Task An_answer_saved_before_roles_were_kept_is_never_shown_again()
    {
        // review of the follow-up: a request saved by the app before the follow-up has no role or staff file with it
        var owner = await app.Business();
        var customer = await owner.Create("/customers", new { name = "Customer" });
        var person = await app.Member(owner, "manager");
        var member = Id((await owner.Ok("GET", "/team")).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("userId").GetGuid() == person.UserId));
        var book = await owner.Create("/cash-books", new { name = "Bank", type = "debit" });
        var pay = new { fromType = "customer", fromId = customer, toType = "cashBook", toId = book, amount = 50, date = Today };
        (string Path, object Body, string List)[] requests = [("/bulk-entry", new[] { Row(customer) }, "/records"), ("/invoices", Doc(customer, 100), "/invoices"), ("/payments", pay, "/payments")];
        var keys = requests.Select(_ => NewKey()).ToArray();
        for (var i = 0; i < keys.Length; i++) Assert.Equal(200, (await person.Call("POST", requests[i].Path, requests[i].Body, keys[i])).Status);
        // the row as the older app wrote it, with something in the answer that only a manager may see
        await AppFixture.Sql(app.AdminDb, $$"""UPDATE saved_requests SET request = split_part(request, ' ', 1) || ' ' || split_part(request, ' ', 2), response = '{"secretOfManager":123}' WHERE tenant_id = '{{owner.TenantId}}'""");
        var before = new List<int>(); foreach (var r in requests) before.Add(await Count(owner, r.List));
        var owes = await Owes(owner, customer);

        foreach (var role in new[] { "staff", "manager" }) // the same role gets no answer either: nobody can tell for which role it was made
        {
            await owner.Ok("PUT", "/team/members/" + member, new { role, active = true });
            for (var i = 0; i < keys.Length; i++)
            {
                Assert.Equal(200, await person.Status("GET", requests[i].List)); // the page itself is still open to this role
                var (status, body) = await person.Call("POST", requests[i].Path, requests[i].Body, keys[i]);
                Assert.DoesNotContain("secretOfManager", body.ToString());
                Assert.Equal((409, "access_unknown"), (status, body.TryGetProperty("code", out var code) ? code.GetString() : ""));
                Assert.Equal(before[i], await Count(owner, requests[i].List));
            }
        }
        Assert.Equal(owes, await Owes(owner, customer));
    }

    [DbFact]
    public async Task Every_other_change_of_access_stops_a_repeat_too()
    {
        var owner = await app.Business();
        var customer = await owner.Create("/customers", new { name = "Customer" });
        var (one, two) = (await owner.Create("/staff", new { name = "One" }), await owner.Create("/staff", new { name = "Two" }));
        var person = await app.Member(owner, "staff", one);
        var member = Id((await owner.Ok("GET", "/team")).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("userId").GetGuid() == person.UserId));
        var key = NewKey();
        async Task<(int, string?)> again() { var (s, b) = await person.Call("POST", "/bulk-entry", new[] { Row(customer) }, key); return (s, s == 200 ? null : b.TryGetProperty("code", out var c) ? c.GetString() : ""); }
        Task tenant(string set) => AppFixture.Sql(app.AdminDb, $"UPDATE tenants SET {set} WHERE id = '{owner.TenantId}'");
        Assert.Equal((200, null), await again());

        // another staff file
        await owner.Ok("PUT", "/team/members/" + member, new { role = "staff", staffId = two, active = true });
        Assert.Equal((409, "access_changed"), await again());
        await owner.Ok("PUT", "/team/members/" + member, new { role = "staff", staffId = one, active = true });
        Assert.Equal((200, null), await again());
        // the subscription ended: the business can only read
        await tenant("status = 'suspended'");
        Assert.Equal((402, "read_only"), await again());
        await tenant("status = 'active', paid_until = now() + interval '1 year'");
        Assert.Equal((200, null), await again());
        Assert.Equal(1, await Count(owner, "/records"));

        // the plan no longer has the page
        var cheque = new { chequeNo = "1", chequeDate = Today, amount = 500, customerId = customer };
        var k2 = NewKey();
        Assert.Equal(200, (await owner.Call("POST", "/cheques-in", cheque, k2)).Status);
        await tenant("plan = 'basic'");
        Assert.Equal(403, (await owner.Call("POST", "/cheques-in", cheque, k2)).Status);
        await tenant("plan = 'full'");
        Assert.Equal(200, (await owner.Call("POST", "/cheques-in", cheque, k2)).Status);
        Assert.Equal(1, await Count(owner, "/cheques-in"));
    }

    [DbFact]
    public async Task A_failure_late_in_the_request_leaves_nothing()
    {
        // the first row is fine, the second is refused inside the same save: no entry, no number used, no key
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        var key = NewKey();
        await AppFixture.Sql(app.AdminDb, $"CREATE OR REPLACE FUNCTION test_fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF NEW.tenant_id = '{c.TenantId}' AND NEW.service_charge = 777 THEN RAISE EXCEPTION 'test'; END IF; RETURN NEW; END $$; CREATE TRIGGER test_fail AFTER INSERT ON records FOR EACH ROW EXECUTE FUNCTION test_fail()");
        try { Assert.True((await c.Call("POST", "/invoices", Doc(customer, 100, 777), key)).Status >= 400); }
        finally { await AppFixture.Sql(app.AdminDb, "DROP TRIGGER test_fail ON records; DROP FUNCTION test_fail()"); }
        Assert.Equal((0, 0, 0m), (await Count(c, "/invoices"), await Count(c, "/records"), await Owes(c, customer)));
        await using (var db = AppFixture.Context(app.AppDb, c.TenantId)) Assert.Equal(0, await db.SavedRequests.CountAsync());
        // the same key can be used for the retry, and it is saved once
        foreach (var _ in new[] { 1, 2 }) Assert.Equal(200, (await c.Call("POST", "/invoices", Doc(customer, 100, 777), key)).Status);
        Assert.Equal(1, await Count(c, "/invoices"));
    }

    [DbFact]
    public async Task Lists_that_hold_money_are_saved_once_too()
    {
        var c = await app.Business();
        var customer = await c.Create("/customers", new { name = "Customer" });
        foreach (var (path, body) in new (string, object)[] {
            ("/cheques-in", new { chequeNo = "1", chequeDate = Today, amount = 500, customerId = customer }), ("/bills", new { name = "Water", amount = 90, nextDue = Today }), ("/customers", new { name = "Second" }) })
        {
            var (key, before) = (NewKey(), await Count(c, path));
            foreach (var _ in new[] { 1, 2 }) { var (s, b) = await c.Call("POST", path, body, key); Assert.True(s == 200, $"{path} {s} {b}"); }
            Assert.Equal((path, before + 1), (path, await Count(c, path)));
        }
    }

    [DbFact]
    public void Every_saving_route_has_the_protection_or_is_on_this_list()
    {
        // A new POST route fails here until somebody adds .SaveOnce() or writes down why it is not needed.
        string[] without =
        [
            // sign-in and secret links: an answer with a token or a link must not be stored
            "/admin/users/reset-link", "/auth/accept-invite", "/auth/change-password", "/auth/login", "/auth/logout", "/auth/refresh", "/auth/register", "/auth/reset", "/auth/switch",
            // a backup goes only into an empty business; a file is not JSON
            "/data/import", "/entity-documents/{id:guid}/archive", "/files/",
            // no money: one row for a person and day, days that overlap are refused, a second decision changes nothing
            "/hr/attendance", "/hr/leave", "/hr/leave/{id:guid}/{decision:regex(^(approve|reject|cancel)$)}",
            // opening balances have their own lock and key, and a correction must show the amounts that were seen (GAP-096)
            "/opening/correct", "/opening/date", "/opening/preview", "/opening/save",
            // a draft of a rule or a planned settings change has no effect before an approval and can be thrown away
            "/service-rules/", "/service-rules/switch", "/service-rules/{id:guid}/{decision:regex(^(approve|stop)$)}",
            "/settings/revisions/", "/settings/revisions/{id:guid}/{decision:regex(^(approve|reject|cancel)$)}",
            // reminders and documents: no money
            "/staff-reminders/{id:guid}/close", "/staff-reminders/{id:guid}/done/{staffId:guid}", "/staff-reminders/{id:guid}/reply",
            "/team/invitations", "/team/members/{id:guid}/reset-link", "/tracked-documents/{id:guid}/move", "/tracked-documents/{id:guid}/return",
        ];
        var found = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true && e.Metadata.GetMetadata<SaveOnceExtensions.Marker>() == null)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/').Replace("api/v1/", "")).Order(StringComparer.Ordinal).ToArray();
        Assert.True(without.SequenceEqual(found), "Routes without .SaveOnce():\n" + string.Join("\n", found));
    }

    // ---------- finding 6: the customer on an issued invoice ----------

    [DbFact]
    public async Task Going_back_to_the_first_customer_brings_back_the_details_of_the_issue()
    {
        var c = await app.Business();
        var first = await c.Create("/customers", new { name = "Old name", vatTrn = "TRN-OLD", address = "Old street" });
        var second = await c.Create("/customers", new { name = "Second" });
        var inv = await c.Create("/invoices", Doc(first, 100));
        await c.Ok("PUT", "/customers/" + first, new { name = "New name", vatTrn = "TRN-NEW", address = "New street" });
        async Task<string> after(Guid customer)
        {
            await c.Ok("PUT", "/invoices/" + inv, Doc(customer, 100));
            var b = (await c.Ok("GET", "/invoices/" + inv)).GetProperty("billTo");
            return $"{b.GetProperty("name")} {b.GetProperty("vatTrn")} {b.GetProperty("address")}".Trim();
        }
        Assert.Equal("Second", await after(second));
        Assert.Equal("Old name TRN-OLD Old street", await after(first));
        // each step can be read as it was
        var versions = (await c.Ok("GET", "/invoices/" + inv)).GetProperty("versions").EnumerateArray().ToArray();
        var names = new List<string>();
        foreach (var v in versions) names.Add((await c.Ok("GET", $"/invoices/{inv}/versions/{Id(v)}")).GetProperty("document").GetProperty("billToName").GetString()!);
        Assert.Equal(["Second", "Old name"], names);
    }

    [DbFact]
    public async Task A_payment_stays_with_the_customer_who_paid()
    {
        var c = await app.Business();
        var (payer, other) = (await c.Create("/customers", new { name = "Payer" }), await c.Create("/customers", new { name = "Other" }));
        var book = await c.Create("/cash-books", new { name = "Bank", type = "debit" });
        var inv = await c.Create("/invoices", Doc(payer, 100));
        await c.Ok("POST", $"/invoices/{inv}/payments", new { into = book, amount = 105 });
        Assert.Equal(0, await Owes(c, payer));
        await c.Ok("PUT", "/invoices/" + inv, Doc(other, 100));
        // the wrong customer has the money as an advance, the right one owes the invoice; nothing is lost or counted twice
        Assert.Equal((-105m, 105m), (await Owes(c, payer), await Owes(c, other)));
        Assert.Equal(105m, Num((await c.Ok("GET", "/invoices/" + inv)).GetProperty("state"), "outstanding"));
        await c.Ok("PUT", "/invoices/" + inv, Doc(payer, 100));
        Assert.Equal((0m, 0m), (await Owes(c, payer), await Owes(c, other)));
    }

    // ---------- findings 2 and 3: looking back ----------

    [DbFact]
    public async Task An_old_date_is_worked_out_from_today_and_says_so()
    {
        var c = await app.Business();
        var s = System.Text.Json.Nodes.JsonNode.Parse((await c.Ok("GET", "/settings")).GetRawText())!;
        s["approvals"] = true;
        await c.Ok("PUT", "/settings", s);
        var customer = await c.Create("/customers", new { name = "Customer" });
        var now = LedgerLoader.DubaiNow();
        string day(int back) => now.AddDays(-back).ToString("yyyy-MM-dd");
        var inv = await c.Create("/invoices", new { kind = "invoice", date = day(40), customerId = customer, vatApplicable = false, lines = new[] { 100, 50, 30 }.Select(x => new { description = "Service " + x, qty = 1, govFee = 0, serviceFee = x, discount = 0 }) });
        var lines = (await c.Ok("GET", "/invoices/" + inv)).GetProperty("records").EnumerateArray().ToDictionary(r => (int)Num(r, "serviceCharge"), Id);
        await c.Ok("POST", "/work-items/" + lines[100], new { action = "complete", completedOn = day(38) });
        await c.Ok("POST", "/work-items/" + lines[50], new { action = "complete", completedOn = day(5) });
        foreach (var _ in new[] { 1, 2 }) await c.Ok("POST", $"/records/{lines[100]}/approve", await c.Seen($"/records/{lines[100]}/approve"));
        async Task<JsonElement> check(int from, int to) => await c.Ok("GET", $"/reports/finance-check?from={day(from)}&to={day(to)}");
        string figures(JsonElement e) => e.GetProperty("accounts") + " " + e.GetProperty("income");

        var before = await check(45, 30);
        Assert.Equal((100m, 80m), (Num(before.GetProperty("income"), "byEntryDateAtCutoff"), Num(before.GetProperty("income"), "notFinishedAtCutoff")));
        Assert.Equal(figures(before), figures(await check(45, 30))); // asking again gives the same
        Assert.Contains("Provisional", before.GetProperty("basis").GetString());

        // rejected today: it leaves the old period as well (which one is right is PB-Q13; no policy is approved), and the answer names it
        await c.Ok("POST", $"/records/{lines[30]}/reject", await c.Seen($"/records/{lines[30]}/reject", new { reason = "Not ordered" }));
        var after = await check(45, 30);
        Assert.Equal((180m, 150m), (Num(before.GetProperty("accounts")[0], "closing"), Num(after.GetProperty("accounts")[0], "closing")));
        Assert.Contains(after.GetProperty("lateChanges").EnumerateArray(), x => x.GetProperty("what").GetString() == "rejected" && x.GetProperty("changedOn").GetString() == day(0));
        // finished work of two periods is counted once
        decimal done(JsonElement e) => Num(e.GetProperty("income"), "byCompletionDate");
        Assert.Equal((100m, 50m, 150m), (done(after), done(await check(29, 0)), done(await check(45, 0))));
        // the entry itself keeps its date, amount and reason
        var rejected = (await c.Ok("GET", "/records?from=" + day(41))).EnumerateArray().Single(r => Id(r) == lines[30]);
        Assert.Equal((day(40), 30m, "Not ordered"), (rejected.GetProperty("date").GetString(), Num(rejected, "serviceCharge"), rejected.GetProperty("rejectReason").GetString()));
    }
}
