using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ProBookz.Tests;

/// <summary>P01: sign-in, membership, business separation, role and plan rules, audit. Synthetic data only.</summary>
[Collection("app")]
public class AccessTests(AppFixture app)
{
    // the real day: the lists show the present month when no dates are given
    private static readonly string Today = ProBookz.Infrastructure.LedgerLoader.DubaiNow().ToString("yyyy-MM-dd");
    private static string Text(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? "" : e.GetRawText();
    private static object Row(Guid customer, Guid? book = null, Guid? agent = null) => new
    {
        date = Today, customerId = customer, application = "Synthetic service", amount = 0, cashBookId = book, agentId = agent,
        cusDiscount = 0, serviceCharge = 100, agentCommission = 0, agentFee = 0, vat = false,
    };
    private static object Invoice(Guid customer) => new
    {
        kind = "invoice", date = Today, customerId = customer, vatApplicable = false,
        lines = new[] { new { description = "Synthetic line", qty = 1, govFee = 0, serviceFee = 100, discount = 0 } },
    };

    // ---------------- every route ----------------

    private IEnumerable<RouteEndpoint> Routes() => app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/v1"));
    private static string Fill(RouteEndpoint e) => "/" + string.Join('/', e.RoutePattern.PathSegments.Select(s => string.Concat(s.Parts.Select(p => p switch
    {
        Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart l => l.Content,
        Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart { Name: "month" } => "2026-12",
        Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart { Name: "decision" } => "approve",
        Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart { Name: "action" } => "cancel",
        _ => Guid.Empty.ToString(),
    }))).Skip(2));
    private static string Method(RouteEndpoint e) => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0];

    [DbFact]
    public async Task Every_route_except_sign_in_needs_a_signed_in_user()
    {
        string[] open = ["/auth/register", "/auth/login", "/auth/refresh", "/auth/logout", "/auth/accept-invite", "/auth/reset"];
        var anonymous = app.Anonymous();
        var n = 0;
        foreach (var e in Routes())
        {
            var path = Fill(e);
            if (open.Contains(path) || path.StartsWith("/auth/invite/") || path.StartsWith("/auth/reset/")) { Assert.Null(e.Metadata.GetMetadata<IAuthorizeData>()); continue; }
            Assert.True(await anonymous.Status(Method(e), path) == 401, $"{Method(e)} {path} is open");
            n++;
        }
        Assert.True(n > 150, $"only {n} routes found");
    }

    [DbFact]
    public async Task Every_business_route_refuses_a_user_without_a_business()
    {
        var owner = await app.Business();
        var staff = await app.Member(owner, "staff");
        var id = (await owner.Ok("GET", "/team")).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("role").GetString() == "staff").GetProperty("id").GetGuid();
        await owner.Ok("PUT", $"/team/members/{id}", new { role = "staff", staffId = (Guid?)null, active = false });
        foreach (var e in Routes())
        {
            var path = Fill(e);
            if (path.StartsWith("/auth/")) continue;
            // a body that cannot be read may be refused first (400/415); nothing may ever succeed
            var s = await staff.Status(Method(e), path, Method(e) is "GET" or "DELETE" ? null : "{}");
            Assert.True(s is 403 or 400 or 415, $"{Method(e)} {path} answered {s}");
            if (Method(e) == "GET") Assert.True(s is 403 or 400, $"GET {path} answered {s}");
        }
    }

    // ---------------- access ends at once ----------------

    [DbFact]
    public async Task Removed_member_loses_access_with_the_same_token()
    {
        var owner = await app.Business();
        var staff = await app.Member(owner, "staff");
        Assert.Equal(200, await staff.Status("GET", "/customers"));
        var id = (await owner.Ok("GET", "/team")).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("role").GetString() == "staff").GetProperty("id").GetGuid();
        await owner.Ok("PUT", $"/team/members/{id}", new { role = "staff", staffId = (Guid?)null, active = false });
        var (s, body) = await staff.Call("GET", "/customers");
        Assert.Equal(403, s);
        Assert.Equal("no_business", body.GetProperty("code").GetString());
        Assert.Equal(403, await staff.Status("POST", "/customers", new { name = "too late" }));
        Assert.Equal(401, await staff.Status("POST", "/auth/refresh", new { tenantId = owner.TenantId })); // refresh token was cancelled too
    }

    [DbFact]
    public async Task Role_and_plan_changes_work_at_once()
    {
        var owner = await app.Business();
        var acc = await app.Member(owner, "accountant");
        Assert.Equal(200, await acc.Status("GET", "/reports/profit-loss"));
        var id = (await owner.Ok("GET", "/team")).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("role").GetString() == "accountant").GetProperty("id").GetGuid();
        await owner.Ok("PUT", $"/team/members/{id}", new { role = "staff", staffId = (Guid?)null, active = true });
        Assert.Equal(403, await acc.Status("GET", "/reports/profit-loss"));
        Assert.Equal(200, await owner.Status("GET", "/vat"));
        await AppFixture.Sql(app.AdminDb, $"UPDATE tenants SET plan = 'basic' WHERE id = '{owner.TenantId}'");
        Assert.Equal(403, await owner.Status("GET", "/vat"));
    }

    [DbFact]
    public async Task Changing_the_password_ends_every_other_session()
    {
        var one = await app.Business();
        var two = app.Anonymous();
        await two.SignIn("/auth/login", new { email = one.Email, password = Client.Password });
        await one.SignIn("/auth/change-password", new { currentPassword = Client.Password, newPassword = Client.Password + "2" });
        Assert.Equal(200, await one.Status("GET", "/customers"));
        var (s, body) = await two.Call("GET", "/customers");
        Assert.Equal((401, "session_ended"), (s, body.GetProperty("code").GetString()));
        Assert.Equal(401, await two.Status("POST", "/auth/refresh", new { }));
    }

    [DbFact]
    public async Task Expired_access_is_refused()
    {
        var c = await app.Business();
        // access token: the same one that works, made again with a time that has passed (2 minutes, more than the 1 minute allowed for clocks)
        var cfg = app.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
        string Token(int minutes) => new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CreateToken(new Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor
        {
            Issuer = cfg["Jwt:Issuer"], Audience = cfg["Jwt:Audience"], NotBefore = DateTime.UtcNow.AddMinutes(-30), IssuedAt = DateTime.UtcNow.AddMinutes(-30), Expires = DateTime.UtcNow.AddMinutes(minutes),
            Claims = new Dictionary<string, object> { ["sub"] = c.UserId.ToString(), ["sv"] = "0", ["tid"] = c.TenantId.ToString() },
            SigningCredentials = new(new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(cfg["Jwt:Key"]!)), "HS256"),
        });
        var good = c.Token;
        c.UseToken(Token(5));
        Assert.Equal(200, await c.Status("GET", "/customers"));
        c.UseToken(Token(-2));
        Assert.Equal(401, await c.Status("GET", "/customers"));
        Assert.Equal(401, await c.Status("POST", "/customers", new { name = "too late" }));
        c.UseToken(good);

        // the refresh cookie
        await AppFixture.Sql(app.AdminDb, $"UPDATE refresh_tokens SET expires_at = now() - interval '1 second' WHERE user_id = '{c.UserId}'");
        Assert.Equal(401, await c.Status("POST", "/auth/refresh", new { tenantId = c.TenantId }));

        // an invitation
        var link = (await c.Ok("POST", "/team/invitations", new { email = AppFixture.NewEmail(), role = "staff" })).GetProperty("link").GetString()!;
        var secret = link[(link.LastIndexOf('/') + 1)..];
        Assert.Equal(200, await app.Anonymous().Status("GET", "/auth/invite/" + secret));
        await AppFixture.Sql(app.AdminDb, $"UPDATE invitations SET expires_at = now() - interval '1 second' WHERE tenant_id = '{c.TenantId}'");
        Assert.Equal(404, await app.Anonymous().Status("GET", "/auth/invite/" + secret));
        Assert.Equal(400, await app.Anonymous().Status("POST", "/auth/accept-invite", new { token = secret, name = "Late person", password = Client.Password }));

        // a password reset link
        var reset = ProBookz.Api.Auth.TokenService.NewSecret();
        await AppFixture.Sql(app.AdminDb, $"INSERT INTO password_resets (id, created_at, user_id, token_hash, expires_at, created_by) VALUES (gen_random_uuid(), now(), '{c.UserId}', '{ProBookz.Api.Auth.TokenService.Hash(reset)}', now() + interval '1 hour', '{c.UserId}')");
        Assert.Equal(200, await app.Anonymous().Status("GET", "/auth/reset/" + reset));
        await AppFixture.Sql(app.AdminDb, $"UPDATE password_resets SET expires_at = now() - interval '1 second' WHERE user_id = '{c.UserId}'");
        Assert.Equal(404, await app.Anonymous().Status("GET", "/auth/reset/" + reset));
        Assert.Equal(400, await app.Anonymous().Status("POST", "/auth/reset", new { token = reset, password = Client.Password + "3" }));

        // a subscription that ended: reading works, writing does not
        await AppFixture.Sql(app.AdminDb, $"UPDATE tenants SET status = 'trial', trial_ends_on = current_date - 2 WHERE id = '{c.TenantId}'");
        Assert.Equal(200, await c.Status("GET", "/customers"));
        Assert.Equal(402, await c.Status("POST", "/customers", new { name = "too late" }));
    }

    [DbFact]
    public async Task Refresh_keeps_the_business_of_the_tab_and_never_picks_another_one()
    {
        var a = await app.Business("Business A");
        var b = await app.Business("Business B");
        // the owner of A also joins B
        var link = (await b.Ok("POST", "/team/invitations", new { email = a.Email, role = "staff" })).GetProperty("link").GetString()!;
        var first = a.TenantId;
        await a.SignIn("/auth/accept-invite", new { token = link[(link.LastIndexOf('/') + 1)..], name = "", password = Client.Password });
        Assert.Equal(b.TenantId, a.TenantId); // the "other tab" is now in B
        var r = await a.Ok("POST", "/auth/refresh", new { tenantId = first });
        Assert.Equal(first, r.GetProperty("session").GetProperty("current").GetProperty("tenantId").GetGuid());
        var other = await app.Business("Business C");
        r = await a.Ok("POST", "/auth/refresh", new { tenantId = other.TenantId });
        Assert.Equal(JsonValueKind.Null, r.GetProperty("session").GetProperty("current").ValueKind);
        Assert.Equal(403, await a.Status("POST", "/auth/switch", new { tenantId = other.TenantId }));
    }

    // ---------------- two businesses ----------------

    [DbFact]
    public async Task Business_B_cannot_see_change_or_delete_anything_of_business_A()
    {
        Client a = await app.Business("A"), b = await app.Business("B");
        var customer = await a.Create("/customers", new { name = "A customer" });
        var company = await a.Create("/companies", new { name = "A company" });
        var office = await a.Create("/office-documents", new { name = "A licence", expiryDate = Today });
        var bodies = new Dictionary<string, object>
        {
            ["/departments"] = new { name = "A dept" }, ["/staff"] = new { name = "A staff", basic = 1 }, ["/agents"] = new { name = "A agent" }, ["/cash-books"] = new { name = "A book", type = "debit" },
            ["/owners"] = new { name = "A partner", share = 10 }, ["/packages"] = new { name = "A package", steps = new[] { new { description = "x", govFee = 1, serviceCharge = 1 } } }, ["/enquiries"] = new { name = "A enquiry", date = Today, phone = "0500000000", service = "x" },
            ["/company-employees"] = new { name = "A employee", companyId = company }, ["/entity-documents"] = new { ownerType = "company", ownerId = company, type = "Licence", expiryDate = Today },
            ["/tracked-documents"] = new { ownerName = "A person", docType = "Passport", holderType = "Office", holderName = "x" }, ["/hub-services"] = new { title = "A service" }, ["/hub-contacts"] = new { name = "A contact" },
            ["/reminders"] = new { title = "A reminder", date = Today }, ["/customer-groups"] = new { name = "A group" }, ["/representatives"] = new { name = "A pro", isPro = true }, ["/services"] = new { name = "A listed service" },
        };
        var rows = new List<(string Path, Guid Id)> { ("/customers", customer), ("/companies", company), ("/office-documents", office) };
        foreach (var (path, body) in bodies) rows.Add((path, await a.Create(path, body)));
        foreach (var (path, id) in rows)
        {
            Assert.Equal(200, await a.Status("GET", $"{path}/{id}"));
            Assert.Equal(404, await b.Status("GET", $"{path}/{id}"));
            Assert.Equal(404, await b.Status("PUT", $"{path}/{id}", bodies.GetValueOrDefault(path, new { name = "taken over" })));
            Assert.Equal(404, await b.Status("DELETE", $"{path}/{id}"));
            Assert.DoesNotContain(id.ToString(), Text(await b.Ok("GET", path)));
            Assert.Equal(200, await a.Status("GET", $"{path}/{id}"));
        }
        await a.Ok("POST", "/bulk-entry", new[] { Row(customer) });
        var invoice = await a.Create("/invoices", Invoice(customer));
        Assert.Equal(404, await b.Status("GET", $"/invoices/{invoice}"));
        Assert.Equal(404, await b.Status("GET", $"/reports/customers/{customer}/statement"));
        foreach (var path in new[] { "/records", "/invoices", "/lookups", "/dashboard", "/reports/customers", "/team/audit", "/data/export", "/work-items", "/search?q=A customer" })
            Assert.DoesNotContain(customer.ToString(), Text(await b.Ok("GET", path)));
    }

    [DbFact]
    public async Task Ids_of_another_business_are_refused_in_every_entry_form()
    {
        Client a = await app.Business("A"), b = await app.Business("B");
        Guid ca = await a.Create("/customers", new { name = "A customer" }), cb = await b.Create("/customers", new { name = "B customer" });
        Guid bookA = await a.Create("/cash-books", new { name = "A book", type = "debit" }), bookB = await b.Create("/cash-books", new { name = "B book", type = "debit" });
        Guid agentA = await a.Create("/agents", new { name = "A agent" }), staffA = await a.Create("/staff", new { name = "A staff" });
        Guid companyA = await a.Create("/companies", new { name = "A company" });
        (string Path, object Body)[] tries =
        [
            ("/bulk-entry", new[] { Row(ca) }), ("/bulk-entry", new[] { Row(cb, book: bookA) }), ("/bulk-entry", new[] { Row(cb, agent: agentA) }),
            ("/invoices", Invoice(ca)),
            ("/payments", new { fromType = "customer", fromId = ca, toType = "cashBook", toId = bookB, amount = 5, date = Today }),
            ("/payments", new { fromType = "customer", fromId = cb, toType = "cashBook", toId = bookA, amount = 5, date = Today }),
            ("/expenses", new { type = "expense", category = "Rent", paidFromType = "cashBook", paidFromId = bookA, amount = 5, date = Today }),
            ("/companies", new { name = "x", customerId = ca }), ("/company-employees", new { name = "x", companyId = companyA }),
            ("/entity-documents", new { ownerType = "company", ownerId = companyA, type = "x", expiryDate = Today }),
            ("/departments", new { name = "x", headStaffId = staffA }), ("/referral-groups", new { name = "x", customerIds = new[] { ca } }),
            ("/staff-reminders", new { title = "x", body = "x", staffIds = new[] { staffA }, date = Today }),
            ("/bills", new { name = "x", amount = 5, dueDay = 1, cashBookId = bookA, category = "Rent" }),
            ("/team/invitations", new { email = AppFixture.NewEmail(), role = "staff", staffId = staffA }),
        ];
        foreach (var (path, body) in tries)
        {
            var (s, r) = await b.Call("POST", path, body);
            Assert.True(s == 400 && (Text(r).Contains("not found", StringComparison.OrdinalIgnoreCase) || Text(r).Contains("choose the customer")), $"{path} answered {s}: {Text(r)}");
        }
        Assert.Equal(0, (await b.Ok("GET", "/records")).GetArrayLength());
    }

    // ---------------- PostgreSQL itself ----------------

    [DbFact]
    public async Task Every_tenant_table_has_a_policy()
    {
        var open = await AppFixture.Sql(app.AdminDb, """
            SELECT string_agg(c.relname, ', ' ORDER BY c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
            WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relname NOT IN ('memberships', 'invitations', 'refresh_tokens')
              AND NOT (c.relrowsecurity AND c.relforcerowsecurity AND EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'tenant_isolation'))
            """);
        Assert.True(open is DBNull or null, "No row security: " + open);
    }

    [DbFact]
    public async Task PostgreSQL_hides_other_businesses_even_from_a_query_without_a_filter()
    {
        Client a = await app.Business("A"), b = await app.Business("B");
        await a.Create("/customers", new { name = "A customer" });
        await b.Create("/customers", new { name = "B customer" });
        Assert.Equal(false, await AppFixture.Sql(app.AppDb, "SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = current_user"));
        Assert.Equal(0L, await AppFixture.Sql(app.AppDb, "SELECT count(*) FROM customers"));
        Assert.Equal("A customer", await AppFixture.Sql(app.AppDb, $"SET app.tenant_id = '{a.TenantId}'; SELECT string_agg(name, ',') FROM customers"));
        Assert.Equal(0L, await AppFixture.Sql(app.AppDb, $"SET app.tenant_id = '{a.TenantId}'; WITH x AS (UPDATE customers SET name = 'x' WHERE tenant_id = '{b.TenantId}' RETURNING 1) SELECT count(*) FROM x"));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => AppFixture.Sql(app.AppDb,
            $"SET app.tenant_id = '{a.TenantId}'; INSERT INTO departments (id, tenant_id, created_at, name) VALUES (gen_random_uuid(), '{b.TenantId}', now(), 'x')"));
        Assert.Equal("42501", ex.SqlState);
        // the platform flag opens entry counts only
        Assert.Equal(0L, await AppFixture.Sql(app.AppDb, "SET app.platform_read = 'on'; SELECT count(*) FROM customers"));
    }

    [DbFact]
    public async Task Many_requests_of_two_businesses_at_once_never_mix()
    {
        Client a = await app.Business("A"), b = await app.Business("B");
        await a.Create("/customers", new { name = "only-A" });
        await b.Create("/customers", new { name = "only-B" });
        await Parallel.ForEachAsync(Enumerable.Range(0, 200), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, _) =>
        {
            var (me, other, c) = i % 2 == 0 ? ("only-A", "only-B", a) : ("only-B", "only-A", b);
            var text = Text(await c.Ok("GET", "/customers"));
            Assert.Contains(me, text);
            Assert.DoesNotContain(other, text);
        });
    }

    [DbFact]
    public async Task Audit_log_can_only_be_added_to()
    {
        var a = await app.Business();
        foreach (var sql in new[] { "UPDATE audit_logs SET action = 'x'", "DELETE FROM audit_logs", "TRUNCATE audit_logs" })
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => AppFixture.Sql(app.AppDb, $"SET app.tenant_id = '{a.TenantId}'; {sql}"))).SqlState);
    }

    // ---------------- roles and plans ----------------

    /// <summary>The provisional role table (GAP-007, PB-Q46). Letters: Owner, Manager, Cfo, Accountant, Staff, Pro.</summary>
    [DbFact]
    public async Task Role_table()
    {
        var owner = await app.Business();
        var people = new Dictionary<char, Client> { ['O'] = owner };
        foreach (var (k, role) in new[] { ('M', "manager"), ('C', "cfo"), ('A', "accountant"), ('S', "staff"), ('P', "pro") }) people[k] = await app.Member(owner, role);
        const string all = "OMCASP", office = "OMCAS", finance = "OMCA", managers = "OMC", approvers = "OC";
        (string Path, string Who)[] table =
        [
            ("/dashboard", all), ("/lookups", all), ("/settings", all), ("/alerts", all), ("/work-items", all), ("/reminders", all), ("/staff-reminders", all), ("/staff", all),
            ("/hr/staff-overview", all), ("/hr/leave", all), ("/hr/attendance?month=2026-12", all), ("/me/payslips", all), ("/companies", all), ("/company-employees", all),
            ("/entity-documents", all), ("/tracked-documents", all), ("/hub-services", all), ("/hub-contacts", all), ("/reports/expiry", all), ("/search?q=ab", all),
            ("/records", office), ("/records/page", office), ("/records/review-set?step=manager", managers), ("/bulk-entry/batches", office), ("/invoices/export", office), ("/invoices", office), ("/customers", office), ("/agents", office), ("/enquiries", office), ("/packages", all), ("/cash-books", office), ("/cash-books/summary", office),
            ("/payments", office), ("/expenses", office), ("/reports/customers", office), ("/reports/receivables", office), ("/reports/agents", office), ("/reports/staff", office),
            ("/cards", office), ("/loans", office), ("/office-documents", office), ("/rents", office), ("/bills", office), ("/cheques-in", office), ("/cheques-out", office), ("/office/overview", office),
            ("/adjustments", finance), ("/reconciliations", finance), ("/bank-lines?cashBookId=" + (await owner.Ok("GET", "/cash-books"))[0].GetProperty("id").GetGuid(), finance), ("/referral-groups", finance), ("/reports/profit-loss", finance), ("/reports/finance-check", finance), ("/reports/commission", finance),
            ("/customer-groups", office), ("/representatives", office), ("/services", office), ("/service-rules", finance), ("/service-rules/names", finance), ("/service-rules/resolve?service=x", all), ("/settings/revisions", managers), ("/opening", approvers),
            ("/vat", finance), ("/payroll", finance), ("/team", managers), ("/owners", approvers), ("/reports/partners", approvers), ("/team/audit", approvers), ("/data/export", approvers),
        ];
        var wrong = new List<string>();
        foreach (var (path, who) in table)
            foreach (var (k, c) in people)
            {
                var s = await c.Status("GET", path);
                if (s != (who.Contains(k) ? 200 : 403)) wrong.Add($"{k} {path}: {s}");
            }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        // writes PRO must not do
        var pro = people['P'];
        var cust = await owner.Create("/customers", new { name = "c" });
        Assert.Equal(403, await pro.Status("POST", "/bulk-entry", new[] { Row(cust) }));
        Assert.Equal(403, await pro.Status("POST", "/customers", new { name = "x" }));
        Assert.Equal(403, await pro.Status("POST", "/invoices", Invoice(cust)));
        // only the owner makes owners and CFOs
        Assert.Equal(400, await people['M'].Status("POST", "/team/invitations", new { email = AppFixture.NewEmail(), role = "cfo" }));
        Assert.Equal(400, await people['C'].Status("POST", "/team/invitations", new { email = AppFixture.NewEmail(), role = "owner" }));
        Assert.Equal(403, await people['A'].Status("POST", "/team/invitations", new { email = AppFixture.NewEmail(), role = "staff" }));
    }

    [DbFact]
    public async Task Basic_plan_refuses_full_plan_modules()
    {
        var o = await app.Business(plan: "basic");
        foreach (var path in new[] { "/companies", "/tracked-documents", "/cards", "/loans", "/bank-lines?cashBookId=" + Guid.NewGuid(), "/vat", "/office/overview", "/rents", "/reports/partners", "/hub-services" })
            Assert.True(await o.Status("GET", path) == 403, path);
        Assert.Equal(200, await o.Status("GET", "/customers"));
        Assert.DoesNotContain("vat", (await o.Ok("GET", "/auth/me")).GetProperty("modules").EnumerateArray().Select(x => x.GetString()));
    }

    [DbFact]
    public async Task Pay_is_visible_to_finance_and_to_the_person_only()
    {
        var owner = await app.Business();
        Guid mine = await owner.Create("/staff", new { name = "Me", basic = 4000, iban = "SYNTHETIC-1" }), other = await owner.Create("/staff", new { name = "Colleague", basic = 7777, iban = "SYNTHETIC-2" });
        var me = await app.Member(owner, "staff", mine);
        var nobody = await app.Member(owner, "staff");
        var acc = await app.Member(owner, "accountant");
        var list = Text(await me.Ok("GET", "/staff"));
        Assert.Contains("Colleague", list);
        Assert.DoesNotContain("7777", list); Assert.DoesNotContain("SYNTHETIC", list);
        var overview = await me.Ok("GET", "/hr/staff-overview");
        Assert.Equal(1, overview.GetArrayLength());
        Assert.Equal(mine, overview[0].GetProperty("id").GetGuid());
        Assert.Equal(0, (await nobody.Ok("GET", "/hr/staff-overview")).GetArrayLength());
        Assert.Contains("7777", Text(await acc.Ok("GET", "/staff")));
        // a staff advance shows in the cash book as an amount without a name
        var book = (await owner.Ok("GET", "/cash-books"))[0].GetProperty("id").GetGuid();
        await owner.Ok("POST", "/expenses", new { type = "staff_advance", category = "Staff advance", hrStaffId = other, paidFromType = "cashBook", paidFromId = book, amount = 321, date = Today, description = "Advance Colleague" });
        Assert.Equal(0, (await me.Ok("GET", "/expenses")).GetArrayLength());
        var st = Text(await me.Ok("GET", $"/cash-books/{book}/statement?from={Today}&to={Today}"));
        Assert.Contains("321", st); Assert.DoesNotContain("Colleague", st);
    }

    /// <summary>GAP-012: while the business uses approvals, a change after the first approval cancels it, and the final approval locks the entry until the owner or CFO reopens it.</summary>
    [DbFact]
    public async Task Approved_entries_are_protected_and_reopened_with_a_reason()
    {
        var owner = await app.Business();
        var cfo = await app.Member(owner, "cfo"); var manager = await app.Member(owner, "manager");
        var accountant = await app.Member(owner, "accountant"); var staff = await app.Member(owner, "staff"); var pro = await app.Member(owner, "pro");
        var cust = await owner.Create("/customers", new { name = "c" });

        async Task<int> Approvals(Client c, bool on)
        {
            var s = JsonNode.Parse((await c.Ok("GET", "/settings")).GetRawText())!; s["approvals"] = on;
            return await c.Status("PUT", "/settings", s);
        }
        async Task<Guid> Entry() { await staff.Ok("POST", "/bulk-entry", new[] { Row(cust) }); return (await owner.Ok("GET", "/records?status=pending"))[0].GetProperty("id").GetGuid(); }
        object Edit(decimal charge) => new { date = Today, customerId = cust, application = "service", amount = 10, serviceCharge = charge, cusDiscount = 0, vatAmount = 0, agentCommission = 0, agentFee = 0 };
        async Task<string> State(Guid id)
        {
            var r = (await owner.Ok("GET", "/records")).EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
            return $"{r.GetProperty("status")} {r.GetProperty("serviceCharge").GetDecimal():0}";
        }

        Assert.Equal(200, await Approvals(owner, true));
        Assert.Equal(400, await Approvals(manager, false)); // no way around the rule
        var id = await Entry(); var path = "/records/" + id;
        Assert.Equal(200, await staff.Status("PUT", path, Edit(21)));

        Assert.Equal(200, await manager.Status("POST", path + "/approve", await manager.Seen(path + "/approve")));
        Assert.Equal(400, await staff.Status("PUT", path, Edit(22)));
        Assert.Equal(400, await accountant.Status("PUT", path, Edit(22)));
        Assert.Equal(200, await manager.Status("PUT", path, Edit(23)));
        Assert.Equal("pending 23", await State(id)); // the approval was for 21, not for 23

        Assert.Equal(200, await manager.Status("POST", path + "/approve", await manager.Seen(path + "/approve")));
        Assert.Equal(200, await cfo.Status("POST", path + "/approve", await cfo.Seen(path + "/approve")));
        foreach (var c in new[] { staff, accountant, manager, cfo, owner }) Assert.Equal(400, await c.Status("PUT", path, Edit(24)));
        Assert.Equal(403, await pro.Status("PUT", path, Edit(24)));
        Assert.Equal(400, await manager.Status("POST", path + "/reject", await manager.Seen(path + "/reject", new { reason = "Wrong price" })));
        Assert.Equal(400, await manager.Status("POST", path + "/restore", await manager.Seen(path + "/restore")));
        foreach (var c in new[] { manager, owner }) Assert.Equal(400, await c.Status("DELETE", path, await c.Seen(path, new { reason = "Wrong price" })));
        Assert.Equal("cfo_approved 23", await State(id));
        Assert.Equal(403, await staff.Status("POST", path + "/reopen", await staff.Seen(path + "/reopen", new { reason = "Wrong price" })));
        Assert.Equal(400, await manager.Status("POST", path + "/reopen", await manager.Seen(path + "/reopen", new { reason = "Wrong price" })));
        Assert.Equal(400, await cfo.Status("POST", path + "/reopen", await cfo.Seen(path + "/reopen", new { reason = " " })));
        Assert.Equal(200, await cfo.Status("POST", path + "/reopen", await cfo.Seen(path + "/reopen", new { reason = "Wrong price" })));
        Assert.Equal(200, await staff.Status("PUT", path, Edit(25)));
        Assert.Equal("pending 25", await State(id));

        // an invoice is protected by its approved entries; finishing the work stays possible
        var inv = await staff.Create("/invoices", Invoice(cust));
        var work = (await owner.Ok("GET", "/invoices/" + inv)).GetProperty("records")[0].GetProperty("id").GetGuid();
        await owner.Ok("POST", $"/records/{work}/approve", await owner.Seen($"/records/{work}/approve")); await owner.Ok("POST", $"/records/{work}/approve", await owner.Seen($"/records/{work}/approve"));
        Assert.Equal(400, await staff.Status("PUT", "/invoices/" + inv, Invoice(cust)));
        Assert.Equal(400, await manager.Status("POST", $"/invoices/{inv}/void", await manager.Seen($"/invoices/{inv}/void", new { reason = "Wrong customer" })));
        Assert.Equal(400, await pro.Status("POST", "/work-items/" + work, new { agentCommission = 5, agentFee = 0, action = "save" }));
        Assert.Equal(200, await pro.Status("POST", "/work-items/" + work, new { agentCommission = 0, agentFee = 0, action = "complete" }));
        Assert.Equal(204, await owner.Status("POST", $"/invoices/{inv}/void", await owner.Seen($"/invoices/{inv}/void", new { reason = "Wrong customer" })));

        // without approvals every new entry is final at once, so the rule must not stop daily work
        Assert.Equal(200, await Approvals(cfo, false));
        Assert.Equal(200, await staff.Status("PUT", path, Edit(26)));
    }

    /// <summary>GAP-042: roles that may not open the profit and loss report do not get the profit in another answer.</summary>
    [DbFact]
    public async Task Profit_is_sent_only_to_finance()
    {
        var owner = await app.Business();
        var person = await owner.Create("/staff", new { name = "s", status = "active" });
        var cust = await owner.Create("/customers", new { name = "c" });
        await owner.Ok("POST", "/bulk-entry", new[] { Row(cust) });
        var inv = await owner.Create("/invoices", Invoice(cust));
        foreach (var (role, sees) in new[] { ("owner", true), ("manager", true), ("cfo", true), ("accountant", true), ("staff", false), ("pro", false) })
        {
            var c = role == "owner" ? owner : await app.Member(owner, role, role == "staff" ? person : null);
            var rows = new List<JsonElement>((await c.Ok("GET", "/work-items?show=all")).EnumerateArray());
            if (role != "pro")
            {
                rows.AddRange((await c.Ok("GET", "/records")).EnumerateArray());
                rows.AddRange((await c.Ok("GET", "/invoices/" + inv)).GetProperty("records").EnumerateArray());
                rows.AddRange((await c.Ok("GET", "/reports/staff")).EnumerateArray());
                Assert.Equal(sees, (await c.Text("/records/export")).Split('\n')[0].Contains("Profit"));
            }
            Assert.NotEmpty(rows);
            foreach (var r in rows)
                foreach (var p in new[] { "profit", "recognizedProfit" })
                    if (r.TryGetProperty(p, out var v)) Assert.True(sees == (v.ValueKind == JsonValueKind.Number), $"{role}: {p} = {v}");
        }
    }

    [DbFact]
    public async Task Reminders_are_private_and_replies_carry_the_real_name()
    {
        var owner = await app.Business();
        var sid = await owner.Create("/staff", new { name = "Me" });
        var staff = await app.Member(owner, "staff", sid);
        var r = await owner.Create("/reminders", new { title = "Private note", date = Today, userId = staff.UserId });
        Assert.Equal(0, (await staff.Ok("GET", "/reminders")).GetArrayLength());
        Assert.Equal(404, await staff.Status("DELETE", $"/reminders/{r}"));
        Assert.DoesNotContain("Private note", Text(await staff.Ok("GET", "/dashboard")));
        var task = await owner.Create("/staff-reminders", new { title = "Task", body = "Do it", staffIds = new[] { sid }, date = Today });
        var reply = await staff.Ok("POST", $"/staff-reminders/{task}/reply", new { author = "Someone else", body = "Done" });
        Assert.Equal("staff person", reply.GetProperty("replies")[0].GetProperty("author").GetString());
        var stranger = await app.Member(owner, "staff");
        Assert.Equal(400, await stranger.Status("POST", $"/staff-reminders/{task}/reply", new { body = "x" }));
    }

    // ---------------- super admin ----------------

    [DbFact]
    public async Task Super_admin_manages_plans_but_cannot_open_a_business()
    {
        var owner = await app.Business("Watched");
        var c = await owner.Create("/customers", new { name = "Secret customer" });
        await owner.Ok("POST", "/bulk-entry", new[] { Row(c) });
        var admin = await app.Business("Platform");
        Assert.Equal(403, await admin.Status("GET", "/admin/tenants"));
        await AppFixture.Sql(app.AdminDb, $"UPDATE users SET is_super_admin = true WHERE id = '{admin.UserId}'");
        var row = (await admin.Ok("GET", "/admin/tenants")).EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == owner.TenantId);
        Assert.Contains(row.EnumerateObject(), p => p.Name == "records" && p.Value.GetInt32() == 1);
        Assert.Equal(404, await admin.Status("GET", $"/customers/{c}"));
        Assert.Equal(403, await admin.Status("POST", "/auth/switch", new { tenantId = owner.TenantId }));
        await admin.Ok("PUT", $"/admin/tenants/{owner.TenantId}", new { plan = "basic", status = "active", trialEndsOn = (string?)null, paidUntil = "2030-01-01" });
        await admin.Ok("POST", "/admin/users/reset-link", new { email = owner.Email });
        var log = Text(await owner.Ok("GET", "/team/audit"));
        Assert.Contains("ProBookz super admin", log);
        Assert.Contains("reset link", log);
        // the role rules count for the super admin inside a business too
        await AppFixture.Sql(app.AdminDb, $"UPDATE memberships SET role = 'staff' WHERE user_id = '{admin.UserId}'");
        Assert.Equal(403, await admin.Status("GET", "/team"));
    }

    // ---------------- audit, search, errors, health ----------------

    [DbFact]
    public async Task Team_changes_are_in_the_audit_log()
    {
        var owner = await app.Business();
        await app.Member(owner, "staff");
        var id = (await owner.Ok("GET", "/team")).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("role").GetString() == "staff").GetProperty("id").GetGuid();
        await owner.Ok("PUT", $"/team/members/{id}", new { role = "accountant", staffId = (Guid?)null, active = true });
        await owner.Ok("POST", $"/team/members/{id}/reset-link", new { });
        await owner.Ok("PUT", $"/team/members/{id}", new { role = "accountant", staffId = (Guid?)null, active = false });
        var actions = (await owner.Ok("GET", "/team/audit")).EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        foreach (var a in new[] { "created", "invited", "joined", "updated", "reset link", "access removed" }) Assert.Contains(a, actions);
    }

    [DbFact]
    public async Task Search_shows_only_what_the_user_may_open()
    {
        Client a = await app.Business("A"), b = await app.Business("B");
        await a.Create("/customers", new { name = "Needle 100% LLC" });
        await a.Create("/companies", new { name = "Needle company" });
        Assert.Equal(2, (await a.Ok("GET", "/search?q=needle")).GetArrayLength());
        Assert.Equal(1, (await a.Ok("GET", "/search?q=" + Uri.EscapeDataString("0%"))).GetArrayLength());
        Assert.Equal(0, (await a.Ok("GET", "/search?q=" + Uri.EscapeDataString("%%"))).GetArrayLength());
        Assert.Equal(0, (await b.Ok("GET", "/search?q=needle")).GetArrayLength());
        var pro = await app.Member(a, "pro");
        var hits = await pro.Ok("GET", "/search?q=needle");
        Assert.Equal("company", Assert.Single(hits.EnumerateArray()).GetProperty("group").GetString());
    }

    [DbFact]
    public async Task Bad_input_is_a_clear_400()
    {
        var o = await app.Business();
        foreach (var (path, body) in new[] { ("/bulk-entry", "{\"x\":"), ("/invoices", "{}"), ("/auth/login", "[]"), ("/payments", "{\"date\":\"not a date\"}") })
        {
            var (s, r) = await o.Call("POST", path, body);
            Assert.True(s == 400 && r.TryGetProperty("error", out _), $"{path} answered {s} {Text(r)}");
        }
    }

    [DbFact]
    public async Task Ready_only_when_row_security_works()
    {
        await using var ok = AppFixture.Context(app.AppDb, Guid.Empty);
        await using var super = AppFixture.Context(app.AdminDb, Guid.Empty);
        await using var down = AppFixture.Context("Host=localhost;Port=1;Database=x;Username=x;Password=secret-value;Timeout=1", Guid.Empty);
        var prod = new Env("Production");
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        Assert.Equal(new ProBookz.Api.Common.Health.Report(true, "ok", "ok", "active"), await ProBookz.Api.Common.Health.CheckAsync(ok, prod, log));
        Assert.False((await ProBookz.Api.Common.Health.CheckAsync(super, prod, log)).Ready);
        Assert.Equal("not reachable", (await ProBookz.Api.Common.Health.CheckAsync(down, prod, log)).Database);
    }

    private sealed class Env(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
