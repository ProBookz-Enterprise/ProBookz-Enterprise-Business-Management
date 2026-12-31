using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <summary>One typed or pasted row. Which amounts count depends on the type (see <see cref="OpeningService.Uses"/>).</summary>
public sealed record OpeningInput(string Type, string? Name, decimal? OwesUs, decimal? WeOwe, decimal? Balance, decimal? Limit, string? Customer = null, string? Phone = null);
public sealed record OpeningRequest(DateOnly? Date, List<OpeningInput>? Rows, string? Hash = null);
public sealed record OpeningCorrection(string Type, Guid Id, decimal? OwesUs, decimal? WeOwe, decimal? Balance, string? Reason, OpeningValues? Seen = null);
public sealed record OpeningDateChange(DateOnly? Date, string? Reason);
/// <summary>State: new (the account will be added) | set | same (nothing changes) | error</summary>
public sealed record OpeningPreviewRow(int Row, string Type, string Name, string State, List<string> Problems, OpeningValues Before, OpeningValues After);
public sealed record OpeningValues(decimal OwesUs, decimal WeOwe, decimal Balance, decimal Limit);
public sealed record OpeningPreview(DateOnly Date, string? Hash, List<OpeningPreviewRow> Rows, List<string> Problems, List<string> Warnings, object Totals);

/// <summary>
/// Opening balances of all accounts at one date. Preview first; only the exact previewed rows can be saved, all together or not at all.
/// They change balances only, never income or expenses. A saved opening balance changes only by a correction with a reason.
/// Provisional until PB-Q37 and PB-Q39 are answered: a correction restates the opening balance itself, and one approver is enough.
/// </summary>
public sealed class OpeningService(AppDbContext db, ITenantContext tenant)
{
    /// <summary>Which amounts a type uses: o = they owe us, w = we owe them, b = balance, l = card limit.</summary>
    public static readonly Dictionary<string, string> Uses = new()
    {
        ["customer"] = "ow", ["agent"] = "ow", ["cash"] = "b", ["card"] = "wl", ["loan"] = "w", ["partner"] = "b", ["staff"] = "ob", ["company"] = "",
    };
    private static readonly Dictionary<string, string> Modules = new() { ["partner"] = "partners", ["company"] = "documents", ["loan"] = "banking", ["card"] = "banking" };
    private const decimal Max = 99_999_999_999.99m;

    // ---------- reading ----------

    private sealed record Account(string Type, TenantEntity Entity, string Name, OpeningValues Values, bool Archived, bool Special = false);

    private async Task<List<Account>> AccountsAsync()
    {
        var list = new List<Account>();
        list.AddRange((await db.Customers.ToListAsync()).Select(c => new Account("customer", c, c.Name, Read(c), c.ArchivedAt != null)));
        list.AddRange((await db.Agents.ToListAsync()).Select(a => new Account("agent", a, a.Name, Read(a), a.ArchivedAt != null)));
        list.AddRange((await db.CashBooks.ToListAsync()).Select(c => new Account(c.Type switch { CashBookType.Credit => "card", CashBookType.Loan => "loan", _ => "cash" }, c, c.Name, Read(c),
            c.ArchivedAt != null, c.IsCustomerCard || c.IsServiceAgentCard)));
        list.AddRange((await db.Owners.ToListAsync()).Select(o => new Account("partner", o, o.Name, Read(o), o.ArchivedAt != null)));
        list.AddRange((await db.Staff.ToListAsync()).Select(s => new Account("staff", s, s.Name, Read(s), s.Status == "left")));
        list.AddRange((await db.Companies.ToListAsync()).Select(c => new Account("company", c, c.Name, Read(c), c.ArchivedAt != null)));
        return list;
    }

    private static OpeningValues Read(TenantEntity e) => e switch
    {
        Customer c => new(Math.Max(0, c.OpeningBalance), Math.Max(0, -c.OpeningBalance), 0, 0),
        Agent a => new(a.OpeningReceivable, a.OpeningPayable, 0, 0),
        CashBook { Type: CashBookType.Debit } b => new(0, 0, b.OpeningBalance, 0),
        CashBook b => new(0, Application.Ledger.Ledger.CbOpeningOwed(b), 0, b.CreditLimit),
        Owner o => new(0, 0, o.OpeningBalance, 0),
        Staff s => new(s.AdvanceOpening, 0, s.OpeningBalance, 0),
        _ => new(0, 0, 0, 0),
    };

    private static void Write(TenantEntity e, OpeningValues v)
    {
        switch (e)
        {
            case Customer c: c.OpeningBalance = v.OwesUs - v.WeOwe; break;
            case Agent a: (a.OpeningReceivable, a.OpeningPayable) = (v.OwesUs, v.WeOwe); break;
            case CashBook { Type: CashBookType.Debit } b: b.OpeningBalance = v.Balance; break;
            case CashBook { Type: CashBookType.Credit } b: (b.CreditLimit, b.OpeningBalance) = (v.Limit, v.Limit - v.WeOwe); break; // stored as AVAILABLE
            case CashBook b: b.OpeningBalance = v.WeOwe; break;
            case Owner o: o.OpeningBalance = v.Balance; break;
            case Staff s: (s.AdvanceOpening, s.OpeningBalance) = (v.OwesUs, v.Balance); break;
        }
    }

    private static bool HasMoney(OpeningValues v) => v.OwesUs != 0 || v.WeOwe != 0 || v.Balance != 0;

    public async Task<object> OverviewAsync()
    {
        var s = await db.SettingsAsync();
        var accounts = await AccountsAsync();
        var batches = await db.OpeningBatches.AsNoTracking().OrderByDescending(b => b.CreatedAt).ToListAsync();
        var saved = batches.SelectMany(b => b.Rows).Select(r => r.AccountId).ToHashSet();
        return new
        {
            date = s.OpeningDate, types = Uses.Where(u => Plan(u.Key)).ToDictionary(),
            accounts = accounts.Where(a => a.Type != "company" && !a.Special && Plan(a.Type)).OrderBy(a => a.Name)
                .Select(a => new { a.Type, a.Entity.Id, a.Name, a.Values, isSet = HasMoney(a.Values) || saved.Contains(a.Entity.Id), a.Archived }),
            batches,
        };
    }

    private bool Plan(string type) => !Modules.TryGetValue(type, out var m) || Plans.Includes(tenant.Plan, m);

    // ---------- preview ----------

    public async Task<OpeningPreview> PreviewAsync(OpeningRequest q) => (await WorkOutAsync(q)).Preview;

    private async Task<(OpeningPreview Preview, List<(OpeningInput Input, OpeningPreviewRow Row, Account? Account)> Work)> WorkOutAsync(OpeningRequest q)
    {
        var s = await db.SettingsAsync();
        var problems = new List<string>();
        var warnings = new List<string>();
        var date = q.Date ?? default;
        if (date.Year is < 2000 or > 2100) problems.Add("Enter the opening date.");
        else if (date > Db.Today()) problems.Add("The opening date can't be in the future.");
        else if (s.OpeningDate is { } set && set != date) problems.Add($"The opening date of this business is {set:dd MMM yyyy}. All opening balances use the same date.");

        var accounts = await AccountsAsync();
        var saved = (await db.OpeningBatches.AsNoTracking().Select(b => b.Rows).ToListAsync()).SelectMany(r => r).Select(r => r.AccountId).ToHashSet();
        var input = (q.Rows ?? []).Select((r, i) => (Row: i + 1, Input: r with { Type = r.Type?.Trim() ?? "", Name = r.Name?.Trim() ?? "", Customer = r.Customer?.Trim() ?? "", Phone = r.Phone?.Trim() ?? "" }))
            .Where(x => x.Input.Name != "" || x.Input.Customer != "" || x.Input.OwesUs != null || x.Input.WeOwe != null || x.Input.Balance != null || x.Input.Limit != null).ToList();
        if (input.Count == 0) problems.Add("Enter at least one row.");
        if (input.Count > 2000) { problems.Add("Save at most 2,000 rows at once."); input = []; }
        var twice = input.GroupBy(x => (x.Input.Type, x.Input.Name!.ToLowerInvariant())).Where(g => g.Key.Item2 != "" && g.Count() > 1).Select(g => g.Key).ToHashSet();
        var customersInFile = input.Where(x => x.Input.Type == "customer").Select(x => x.Input.Name!.ToLowerInvariant()).ToHashSet();

        var work = new List<(OpeningInput, OpeningPreviewRow, Account?)>();
        foreach (var (n, r) in input)
        {
            var bad = new List<string>();
            var none = new OpeningValues(0, 0, 0, 0);
            if (!Uses.TryGetValue(r.Type, out var uses)) { work.Add((r, new(n, r.Type, r.Name!, "error", ["Unknown account type."], none, none), null)); continue; }
            if (!Plan(r.Type)) bad.Add("Your plan does not include this kind of account.");
            if (r.Name == "") bad.Add("Enter the name.");
            if (r.Name!.Length > 200) bad.Add("The name is too long.");
            if (twice.Contains((r.Type, r.Name.ToLowerInvariant()))) bad.Add("This name is in the list twice.");
            foreach (var (value, key, what) in new[] { (r.OwesUs, 'o', "They owe us"), (r.WeOwe, 'w', "We owe"), (r.Balance, 'b', "Balance"), (r.Limit, 'l', "Limit") })
            {
                if (value is not { } v) continue;
                if (!uses.Contains(key)) { if (v != 0) bad.Add($"“{what}” is not used for this kind of account."); continue; }
                if (v != decimal.Round(v, 2)) bad.Add($"{what}: use at most two decimals.");
                if (v < 0 && !(key == 'b' && r.Type is "cash" or "partner")) bad.Add($"{what}: enter the amount without a minus.");
                if (Math.Abs(v) > Max) bad.Add($"{what}: the amount is too large.");
            }
            if (r.Type == "customer" && r.OwesUs > 0 && r.WeOwe > 0) bad.Add("A customer either owes you or has an advance. Enter one side.");

            var same = accounts.Where(a => a.Type == r.Type && string.Equals(a.Name.Trim(), r.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count > 1) bad.Add("There are several accounts with this name. Rename them first.");
            var acc = same.Count == 1 ? same[0] : null;
            if (acc == null && r.Type is "cash" or "card" or "loan" && accounts.Any(a => a.Type is "cash" or "card" or "loan" && a.Type != r.Type && a.Name.Trim().Equals(r.Name, StringComparison.OrdinalIgnoreCase)))
                bad.Add("A cash book with this name exists, but it is of another type.");
            if (acc?.Archived == true) bad.Add("This account is archived.");
            if (acc?.Special == true) bad.Add("A customer's or agent's card has no opening balance.");

            var before = acc?.Values ?? none;
            var limit = r.Limit ?? before.Limit;
            var after = new OpeningValues(r.OwesUs ?? 0, r.WeOwe ?? 0, r.Balance ?? 0, uses.Contains('l') ? limit : before.Limit);
            if (r.Type == "card")
            {
                if (limit <= 0) bad.Add("Enter the card limit.");
                else if (after.WeOwe > limit) warnings.Add($"Row {n}: {r.Name} owes more than its limit.");
            }
            if (r.Type == "cash" && after.Balance < 0) warnings.Add($"Row {n}: {r.Name} starts below zero.");
            if (r.Type == "company" && r.Customer != "" && !customersInFile.Contains(r.Customer!.ToLowerInvariant()) && !accounts.Any(a => a.Type == "customer" && !a.Archived && a.Name.Trim().Equals(r.Customer, StringComparison.OrdinalIgnoreCase)))
                bad.Add($"The customer “{r.Customer}” was not found.");
            var isSet = acc != null && (HasMoney(before) || saved.Contains(acc.Entity.Id));
            var state = acc == null ? "new" : before == after || r.Type == "company" ? "same" : "set";
            if (state == "set" && isSet) bad.Add("This account already has an opening balance. Use Correct to change it.");
            work.Add((r, new(n, r.Type, r.Name, bad.Count > 0 ? "error" : state, bad, before, after), acc));
        }

        if (problems.Count == 0)
        {
            var early = await db.Records.CountAsync(r => r.Date < date) + await db.Payments.CountAsync(p => p.Date < date) + await db.Expenses.CountAsync(e => e.Date < date);
            if (early > 0) warnings.Add($"{early} entries, payments or expenses are dated before the opening date. They count on top of the opening balances.");
        }
        var rows = work.Select(w => w.Item2).ToList();
        if (problems.Count == 0 && rows.Count > 0 && rows.All(r => r.State == "same")) problems.Add("Everything in this list is already saved. Nothing to do.");
        var clean = problems.Count == 0 && rows.All(r => r.State != "error");
        // the fingerprint covers what was typed and what is saved now: a change on either side needs a new preview
        var text = JsonSerializer.Serialize(new { db.TenantId, date, rows = work.Select(w => new { w.Item1, w.Item2 }) });
        var hash = clean ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))) : null;
        var count = rows.Where(r => r.State is "new" or "set").ToList();
        var totals = Uses.Keys.Where(t => count.Any(r => r.Type == t)).ToDictionary(t => t, t => new
        {
            accounts = count.Count(r => r.Type == t), owesUs = count.Where(r => r.Type == t).Sum(r => r.After.OwesUs),
            weOwe = count.Where(r => r.Type == t).Sum(r => r.After.WeOwe), balance = count.Where(r => r.Type == t).Sum(r => r.After.Balance),
        });
        return (new OpeningPreview(date, hash, rows, problems, warnings, totals), work);
    }

    // ---------- saving ----------

    /// <summary>Saves exactly the previewed rows in one transaction. Sending the same preview again returns the first result.</summary>
    public async Task<(OpeningBatch Batch, bool Already)> SaveAsync(OpeningRequest q)
    {
        Db.Require(!string.IsNullOrWhiteSpace(q.Hash), "Preview the list first.");
        await using var tx = await db.BeginAsync();
        var s = await LockAsync();
        if (await db.OpeningBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Hash == q.Hash) is { } done) return (done, true);
        var (preview, work) = await WorkOutAsync(q);
        Db.Require(preview.Hash == q.Hash, preview.Problems.FirstOrDefault() ?? "The list or an account changed after the preview. Nothing was saved. Preview it again.");

        var rows = new List<OpeningRow>();
        var customers = new Dictionary<string, Customer>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in await db.Customers.ToListAsync()) customers.TryAdd(c.Name.Trim(), c);
        foreach (var (input, row, acc) in work.OrderBy(w => w.Input.Type == "company")) // companies last: their customer may be new in the same list
        {
            if (row.State == "same") continue;
            var e = acc?.Entity ?? Add(input, s, customers);
            Write(e, row.After);
            rows.Add(Line(row.Type, e.Id, row.Name, acc == null, row.Before, row.After));
        }
        s.OpeningDate = preview.Date;
        var batch = await BatchAsync("batch", preview.Date, preview.Hash!, rows, "");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return (batch, false);
    }

    private TenantEntity Add(OpeningInput r, TenantSettings s, Dictionary<string, Customer> customers)
    {
        TenantEntity e = r.Type switch
        {
            "customer" => customers[r.Name!] = new Customer { Name = r.Name!, Phone = r.Phone! },
            "agent" => new Agent { Name = r.Name!, Phone = r.Phone!, CommissionSettlement = s.DefaultCommissionSettlement },
            "cash" => new CashBook { Name = r.Name!, Type = CashBookType.Debit },
            "card" => new CashBook { Name = r.Name!, Type = CashBookType.Credit },
            "loan" => new CashBook { Name = r.Name!, Type = CashBookType.Loan },
            "partner" => new Owner { Name = r.Name!, Phone = r.Phone! },
            "staff" => new Staff { Name = r.Name!, Phone = r.Phone! },
            _ => new Company { Name = r.Name!, CustomerId = r.Customer == "" ? null : customers[r.Customer!].Id },
        };
        db.Add(e);
        return e;
    }

    public async Task<OpeningBatch> CorrectAsync(OpeningCorrection c)
    {
        var reason = Reason(c.Reason);
        Db.Require(Uses.TryGetValue(c.Type ?? "", out var uses) && uses != "" && Plan(c.Type!), "Unknown account type.");
        await using var tx = await db.BeginAsync();
        var s = await LockAsync();
        var acc = (await AccountsAsync()).FirstOrDefault(a => a.Type == c.Type && a.Entity.Id == c.Id) ?? throw new BusinessRuleException("Account not found.");
        Db.Require(!acc.Special, "A customer's or agent's card has no opening balance.");
        var after = new OpeningValues(uses!.Contains('o') ? c.OwesUs ?? 0 : 0, uses.Contains('w') ? c.WeOwe ?? 0 : 0, uses.Contains('b') ? c.Balance ?? 0 : 0, acc.Values.Limit);
        // the reason belongs to the amounts on the screen, not to newer ones of another person
        Db.Require(c.Seen is { } seen && (seen.OwesUs, seen.WeOwe, seen.Balance) == (acc.Values.OwesUs, acc.Values.WeOwe, acc.Values.Balance), "This opening balance was changed after you opened the page. Reload the page and look at it again.");
        decimal[] all = [after.OwesUs, after.WeOwe, after.Balance];
        Db.Require(all.All(v => v == decimal.Round(v, 2) && Math.Abs(v) <= Max), "Use amounts with at most two decimals.");
        Db.Require(after is { OwesUs: >= 0, WeOwe: >= 0 } && (after.Balance >= 0 || c.Type is "cash" or "partner"), "Enter the amount without a minus.");
        Db.Require(c.Type != "customer" || after.OwesUs == 0 || after.WeOwe == 0, "A customer either owes you or has an advance. Enter one side.");
        Db.Require(after != acc.Values, "The new amounts are the same as before.");
        Write(acc.Entity, after);
        var batch = await BatchAsync("correction", s.OpeningDate ?? Db.Today(), Guid.NewGuid().ToString("N"), [Line(acc.Type, acc.Entity.Id, acc.Name, false, acc.Values, after)], reason);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return batch;
    }

    public async Task<OpeningBatch> ChangeDateAsync(OpeningDateChange c)
    {
        var reason = Reason(c.Reason);
        await using var tx = await db.BeginAsync();
        var s = await LockAsync();
        Db.Require(s.OpeningDate != null, "No opening date is saved yet. It is set with the first list.");
        Db.Require(c.Date is { Year: >= 2000 } d && d <= Db.Today(), "Enter a date that is not in the future.");
        Db.Require(c.Date != s.OpeningDate, "This is already the opening date.");
        var batch = await BatchAsync("date", c.Date!.Value, Guid.NewGuid().ToString("N"), [], $"{s.OpeningDate:yyyy-MM-dd} to {c.Date:yyyy-MM-dd}: {reason}");
        s.OpeningDate = c.Date;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return batch;
    }

    private static string Reason(string? text)
    {
        var r = text?.Trim() ?? "";
        Db.Require(r.Length >= 10, "Enter a reason of at least 10 letters.");
        Db.Require(r.Length <= 500, "The reason is too long.");
        return r;
    }

    private static OpeningRow Line(string type, Guid id, string name, bool added, OpeningValues before, OpeningValues after) => new()
    {
        Type = type, AccountId = id, Name = name, Added = added, OldOwesUs = before.OwesUs, OldWeOwe = before.WeOwe, OldBalance = before.Balance,
        OwesUs = after.OwesUs, WeOwe = after.WeOwe, Balance = after.Balance, Limit = type == "card" ? after.Limit : null,
    };

    /// <summary>Adds the log row (caller saves). A correction logs the difference per side.</summary>
    private async Task<OpeningBatch> BatchAsync(string kind, DateOnly date, string hash, List<OpeningRow> rows, string reason)
    {
        var b = new OpeningBatch
        {
            Kind = kind, OpeningDate = date, Hash = hash, Rows = rows, Reason = reason, Accounts = rows.Count, SavedBy = tenant.UserId,
            SavedByName = await db.Users.Where(u => u.Id == tenant.UserId).Select(u => u.Name).FirstOrDefaultAsync() ?? "",
            OwesUs = rows.Sum(r => r.OwesUs - r.OldOwesUs), WeOwe = rows.Sum(r => r.WeOwe - r.OldWeOwe),
            Cash = rows.Where(r => r.Type != "partner").Sum(r => r.Balance - r.OldBalance), Capital = rows.Where(r => r.Type == "partner").Sum(r => r.Balance - r.OldBalance),
        };
        db.OpeningBatches.Add(b);
        db.AddAudit("added", "OpeningBatch", b.Id, new { b.Kind, b.OpeningDate, b.Accounts, b.OwesUs, b.WeOwe, b.Cash, b.Capital, b.Reason });
        return b;
    }

    private async Task<TenantSettings> LockAsync()
    {
        await db.LockBusinessAsync();
        return await db.SettingsAsync();
    }
}

public static class OpeningEndpoints
{
    public static void MapOpeningEndpoints(this RouteGroupBuilder t)
    {
        // owner and CFO only: this decides every balance of the business (provisional, PB-Q39)
        var g = t.MapGroup("/opening").RequireRoles(Roles.Approvers).WithTags("Opening balances");
        g.MapGet("", async (OpeningService svc) => Results.Ok(await svc.OverviewAsync()));
        g.MapPost("/preview", async (OpeningRequest q, OpeningService svc) => Results.Ok(await svc.PreviewAsync(q)));
        g.MapPost("/save", async (OpeningRequest q, OpeningService svc) => { var (batch, already) = await svc.SaveAsync(q); return Results.Ok(new { batch, already }); });
        g.MapPost("/correct", async (OpeningCorrection c, OpeningService svc) => Results.Ok(await svc.CorrectAsync(c)));
        g.MapPost("/date", async (OpeningDateChange c, OpeningService svc) => Results.Ok(await svc.ChangeDateAsync(c)));
    }
}
