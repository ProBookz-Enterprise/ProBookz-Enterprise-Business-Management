using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Api.Features;

/// <summary>Who confirmed the rules for real use: name, day, and where the written confirmation is.</summary>
public sealed record RuleConfirmation(string? ConfirmedBy, DateOnly? ConfirmedOn, string? Reference);
public sealed record RuleSwitch(bool On, string? ConfirmedBy, DateOnly? ConfirmedOn, string? Reference);

/// <summary>Uses the approved service rules when an entry is saved, and only while the setting AutoRules is on.</summary>
public sealed class RuleService(AppDbContext db, ITenantContext tenant)
{
    private List<ServiceItem>? _services;
    private List<ServiceRule>? _rules;

    public async Task<RuleAnswer> ResolveAsync(string service, decimal amount, DateOnly date, Guid? agentId, Guid? customerId)
    {
        _services ??= await db.ServiceItems.AsNoTracking().ToListAsync();
        _rules ??= await db.ServiceRules.AsNoTracking().Where(r => r.Status == RuleStatus.Approved).ToListAsync();
        var group = customerId == null ? null : await db.Customers.Where(c => c.Id == customerId).Select(c => c.GroupId).FirstOrDefaultAsync();
        return ServiceRules.Resolve(_services, _rules, service, R2(amount), date, agentId, customerId, group);
    }

    /// <summary>
    /// Checks the typed service charge, discount, commission and agent fee against the rules and keeps what was used on the entry. Different values need the owner,
    /// a manager or the CFO, with a reason. The result never changes later: the rules are not asked again for a saved entry.
    /// </summary>
    /// <param name="charge">The service charge as typed (before VAT is taken out). Null: the price is decided elsewhere (package or invoice), so only the agent's side is checked.</param>
    /// <param name="discount">The discount as typed.</param>
    public async Task ApplyAsync(Record r, string service, decimal? charge, decimal discount, string? overrideReason, string where = "")
    {
        var a = await ResolveAsync(service, r.Amount, r.Date, r.AgentId, r.CustomerId);
        decimal commission = a.Commission ?? 0, fee = a.AgentFee ?? 0, off = a.Discount ?? 0;
        var wrong = new List<string>();
        if (a.Problem != null) wrong.Add(a.Problem);
        else
        {
            if (charge is { } typed && a.ServiceCharge is { } price && R2(typed) != price) wrong.Add($"The rule says service charge {price:N2}, not {R2(typed):N2}.");
            if (r.AgentCommission != commission) wrong.Add($"The rule says agent commission {commission:N2}, not {r.AgentCommission:N2}.");
            if (r.AgentFee != fee) wrong.Add($"The rule says agent fee {fee:N2}, not {r.AgentFee:N2}.");
            if (R2(discount) != off) wrong.Add($"The rule says discount {off:N2}, not {R2(discount):N2}.");
        }
        var reason = Allow(wrong, overrideReason, where);
        // an invoice line whose price was changed with a reason keeps that note when an agent is chosen later
        var earlier = r is { InvoiceId: not null, RuleSnapshot: not "" } && JsonNode.Parse(r.RuleSnapshot) is JsonObject old && (old["earlier"] ?? (old["changed"] != null ? old : null)) is { } e ? e.DeepClone() : null;
        r.ServiceItemId = a.ServiceId;
        r.RuleSnapshot = JsonSerializer.Serialize(new
        {
            service = a.Service, category = a.Category, rules = a.RuleIds, notes = a.Notes, byRule = new { commission, agentFee = fee, discount = off, serviceCharge = a.ServiceCharge },
            changed = wrong.Count == 0 ? null : new { reason, by = tenant.UserId, saved = new { commission = r.AgentCommission, agentFee = r.AgentFee, discount = R2(discount), serviceCharge = charge } },
            earlier,
        }, JsonSerializerOptions.Web);
    }

    /// <summary>Other values than the rules need the owner, a manager or the CFO, with a reason.</summary>
    private string Allow(List<string> wrong, string? overrideReason, string where)
    {
        var reason = overrideReason?.Trim() ?? "";
        if (wrong.Count == 0) return reason;
        Db.Require(Roles.Managers.Contains(tenant.Role), where + string.Join(" ", wrong) + " Ask the owner, a manager or the CFO if this job is different.");
        Db.Require(reason.Length >= 10, where + string.Join(" ", wrong) + " To save other values, enter a reason of at least 10 letters.");
        return reason;
    }

    /// <summary>
    /// The price of an invoice or quotation line: service charge for one piece and discount for the line. The agent's side is checked when the agent is chosen.
    /// Returns what was used, for the entry of the line.
    /// </summary>
    public async Task<(Guid? Service, string Snapshot)> CheckLineAsync(Invoice inv, InvoiceLine l, string? overrideReason)
    {
        var a = await ResolveAsync(l.Description, l.Qty * l.GovFee, inv.Date, null, inv.CustomerId);
        decimal net(decimal typed) => inv.VatInclusive ? NetOfVat(typed, inv.VatRate) : typed; // the line holds the amounts without VAT
        var wrong = new List<string>();
        if (a.Problem != null) wrong.Add(a.Problem);
        else
        {
            if (a.ServiceCharge is { } price && l.ServiceFee != net(price)) wrong.Add($"The rule says service charge {price:N2}, not {l.ServiceFee:N2}{(inv.VatInclusive ? " (without VAT)" : "")}.");
            if (l.Discount != net(a.Discount ?? 0)) wrong.Add($"The rule says discount {a.Discount ?? 0:N2}, not {l.Discount:N2}{(inv.VatInclusive ? " (without VAT)" : "")}.");
        }
        var reason = Allow(wrong, overrideReason, l.Description + ": ");
        // a quotation has no entry that could keep the reason, so the audit log keeps it for both
        if (wrong.Count > 0) db.AddAudit("rule_override", nameof(Invoice), inv.Id, new { line = l.Position + 1, l.Description, rule = string.Join(" ", wrong), reason });
        return (a.ServiceId, JsonSerializer.Serialize(new
        {
            service = a.Service, category = a.Category, rules = a.RuleIds, notes = a.Notes, byRule = new { serviceCharge = a.ServiceCharge, discount = a.Discount ?? 0 },
            changed = wrong.Count == 0 ? null : new { reason, by = tenant.UserId, saved = new { serviceCharge = l.ServiceFee, discount = l.Discount } },
        }, JsonSerializerOptions.Web));
    }

    // ---------- who sees what (GAP-097) ----------

    /// <summary>
    /// The answer for a role. Finance roles see everything. Staff type prices and commission, so they get the values, but not the rule ids. A PRO only
    /// chooses the agent of a work item and gets no customer price.
    /// </summary>
    public static RuleAnswer For(string role, RuleAnswer a) => Roles.Finance.Contains(role) ? a
        : role == Roles.Pro ? a with { RuleIds = [], ServiceCharge = null, Discount = null } : a with { RuleIds = [] };

    /// <summary>What was used on a saved entry: finance roles see all, staff the service and the reason, a PRO nothing.</summary>
    public static string SnapshotFor(string role, string snapshot)
    {
        if (snapshot == "" || Roles.Finance.Contains(role)) return snapshot;
        if (role == Roles.Pro || JsonNode.Parse(snapshot) is not JsonObject o) return "";
        return JsonSerializer.Serialize(new { service = o["service"], notes = o["notes"], changed = o["changed"] == null ? null : new { reason = o["changed"]!["reason"] } }, JsonSerializerOptions.Web);
    }

    // ---------- switching the rules on (GAP-094) ----------

    /// <summary>Audit name of a recorded confirmation.</summary>
    public const string Confirmation = "ServiceRulesConfirmation";

    public async Task SwitchAsync(RuleSwitch q, SettingsService settings)
    {
        await using var tx = await db.BeginAsync();
        await db.LockBusinessAsync();
        await settings.SwitchRulesAsync(q.On, q.On ? await ConfirmAsync(new(q.ConfirmedBy, q.ConfirmedOn, q.Reference)) : "Switched off");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>
    /// Writes down who confirmed exactly which rules: the audit log gets the whole list and its fingerprint. The app can't know if the confirmation is
    /// real; the owner or CFO who records it answers for it.
    /// </summary>
    /// <param name="also">A rule that is being approved now.</param>
    public async Task<string> ConfirmAsync(RuleConfirmation c, ServiceRule? also = null)
    {
        var by = c.ConfirmedBy?.Trim() ?? "";
        var where = c.Reference?.Trim() ?? "";
        Db.Require(by.Length is >= 3 and <= 100, "Enter who confirmed the rules.");
        Db.Require(c.ConfirmedOn is { Year: >= 2020 } d && d <= Db.Today(), "Enter the day of the confirmation. It can't be in the future.");
        Db.Require(where.Length is >= 5 and <= 200, "Enter where the written confirmation is, for example the letter or e-mail.");
        var list = (await db.ServiceRules.AsNoTracking().Where(r => r.Status == RuleStatus.Approved).ToListAsync()).Concat(also == null ? [] : [also]).OrderBy(r => r.Id)
            .Select(r => new { r.Id, r.Kind, r.ServiceItemId, r.AgentId, r.CustomerId, r.GroupId, r.Commission, r.AgentFee, r.ServiceCharge, r.Discount, r.FromAmount, r.TargetServiceId, r.EffectiveFrom }).ToList();
        Db.Require(list.Count > 0, "There is no approved rule yet.");
        var print = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(list)))[..12];
        db.AddAudit("added", Confirmation, db.TenantId, new { confirmedBy = by, confirmedOn = c.ConfirmedOn, reference = where, fingerprint = print, rules = list });
        return $"Confirmed by {by} on {c.ConfirmedOn:dd MMM yyyy}. {where}. {list.Count} rules, list {print}.";
    }
}

public static class RuleEndpoints
{
    public static void MapRuleEndpoints(this RouteGroupBuilder t)
    {
        t.MapCrud<ServiceItem>("/services", new()
        {
            ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderBy(x => x.Name),
            Validate = async (s, db) =>
            {
                s.Name = s.Name.Trim(); s.Category = s.Category.Trim();
                if (s.Name == "") return "Enter the service name.";
                s.Aliases = s.Aliases.Select(a => a.Trim()).Where(a => a != "" && !a.Equals(s.Name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var taken = (await db.ServiceItems.AsNoTracking().Where(x => x.Id != s.Id).ToListAsync()).SelectMany(x => x.Aliases.Append(x.Name).Select(n => (n, x.Name))).ToList();
                foreach (var name in s.Aliases.Append(s.Name))
                    if (taken.FirstOrDefault(x => ServiceRules.Key(x.n) == ServiceRules.Key(name)) is { n: not null } hit) return $"“{name}” is already used by the service {hit.Name}.";
                return null;
            },
            CanDelete = async (s, db) => await db.ServiceRules.AnyAsync(r => r.ServiceItemId == s.Id || r.TargetServiceId == s.Id) || await db.Records.IgnoreQueryFilters().AnyAsync(r => r.TenantId == db.TenantId && r.ServiceItemId == s.Id)
                ? $"{s.Name} is used in rules or entries. Archive instead." : null,
            CanArchive = async (s, db) => await db.ServiceRules.AnyAsync(r => r.Status == RuleStatus.Approved && r.Kind == RuleKind.Amount && r.TargetServiceId == s.Id)
                ? $"An amount rule leads to {s.Name}. Stop that rule first." : null,
        });

        var g = t.MapGroup("/service-rules").RequireRoles(Roles.Office).WithTags("Service rules");
        g.MapGet("", async (AppDbContext db) => Results.Ok(await db.ServiceRules.AsNoTracking().OrderBy(r => r.Kind).ThenBy(r => r.FromAmount).ThenByDescending(r => r.EffectiveFrom).ToListAsync())).RequireRoles(Roles.Finance);

        g.MapPost("", async (ServiceRule r, AppDbContext db) =>
        {
            r.Id = Guid.NewGuid(); r.TenantId = db.TenantId; r.CreatedAt = DateTimeOffset.UtcNow;
            (r.Status, r.DecidedBy, r.DecidedAt) = (RuleStatus.Draft, null, null);
            await CheckAsync(r, db);
            db.ServiceRules.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(r);
        }).RequireRoles(Roles.Finance);

        g.MapPut("/{id:guid}", async (Guid id, ServiceRule body, AppDbContext db) =>
        {
            var r = await db.ServiceRules.GetAsync(id, "Rule");
            Db.Require(r.Status == RuleStatus.Draft, "An approved rule can't be changed. Add a new rule with a later first day.");
            (body.Status, body.DecidedBy, body.DecidedAt) = (r.Status, r.DecidedBy, r.DecidedAt);
            Crud.CopyInto(r, body);
            await CheckAsync(r, db);
            await db.SaveChangesAsync();
            return Results.Ok(r);
        }).RequireRoles(Roles.Finance);

        g.MapDelete("/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            var r = await db.ServiceRules.GetAsync(id, "Rule");
            Db.Require(r.Status == RuleStatus.Draft, "Only a draft can be deleted. Stop the rule instead.");
            db.Remove(r);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRoles(Roles.Finance);

        g.MapPost("/{id:guid}/{decision:regex(^(approve|stop)$)}", async (Guid id, string decision, RuleConfirmation? input, AppDbContext db, RuleService rules, ITenantContext tc) =>
        {
            await using var tx = await db.BeginAsync();
            await db.LockBusinessAsync();
            var r = await db.ServiceRules.GetAsync(id, "Rule");
            if (decision == "approve")
            {
                Db.Require(r.Status == RuleStatus.Draft, "This rule was already decided.");
                await CheckAsync(r, db);
                // while the rules are in use, a new one needs the same confirmation as switching them on
                if ((await db.SettingsAsync()).AutoRules) await rules.ConfirmAsync(input ?? new(null, null, null), r);
                r.Status = RuleStatus.Approved;
            }
            else
            {
                Db.Require(r.Status == RuleStatus.Approved, "Only an approved rule can be stopped.");
                r.Status = RuleStatus.Stopped;
            }
            r.DecidedBy = tc.UserId; r.DecidedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" }) { throw new BusinessRuleException(Conflict); }
            await tx.CommitAsync();
            return Results.Ok(r);
        }).RequireRoles(Roles.Approvers);

        g.MapPost("/switch", async (RuleSwitch q, RuleService rules, SettingsService settings) => { await rules.SwitchAsync(q, settings); return Results.Ok(new { q.On }); }).RequireRoles(Roles.Approvers);

        // what the rules say for one job; the entry screens and the test form use the same answer as saving. PRO too: they choose agents on work items.
        // While the rules are off nobody needs the answer to enter a job, so only the finance roles get it, to test the rules.
        t.MapGet("/service-rules/resolve", async (string service, decimal? amount, DateOnly? date, Guid? agentId, Guid? customerId, RuleService rules, AppDbContext db, ITenantContext tc) =>
        {
            var on = (await db.SettingsAsync()).AutoRules;
            if (!on && !Roles.Finance.Contains(tc.Role)) return Results.Ok(new { on, answer = (RuleAnswer?)null });
            return Results.Ok(new { on, answer = (RuleAnswer?)RuleService.For(tc.Role, await rules.ResolveAsync(service, amount ?? 0, date ?? Db.Today(), agentId, customerId)) });
        }).RequireModule("sales").WithTags("Service rules");

        // names to clean up before the list is used: same name written in different ways, and names that are not in the list
        g.MapGet("/names", async (AppDbContext db) =>
        {
            var services = await db.ServiceItems.AsNoTracking().ToListAsync();
            var known = services.SelectMany(s => s.Aliases.Append(s.Name)).Select(ServiceRules.Key).ToHashSet();
            var used = await db.Records.AsNoTracking().GroupBy(r => r.Application).Select(x => new { Name = x.Key, Entries = x.Count() }).ToListAsync();
            var all = used.Select(u => (u.Name, u.Entries)).Concat((await db.SettingsAsync()).ServiceTypes.Select(n => (Name: n, Entries: 0))).Where(x => ServiceRules.Key(x.Name) != "");
            return Results.Ok(all.GroupBy(x => ServiceRules.Key(x.Name)).Where(x => !known.Contains(x.Key))
                .Select(x => new { spellings = x.OrderByDescending(n => n.Entries).Select(n => n.Name.Trim()).Distinct().ToList(), entries = x.Sum(n => n.Entries) })
                .OrderByDescending(x => x.entries).ThenBy(x => x.spellings[0]).Take(300));
        }).RequireRoles(Roles.Finance);
    }

    private const string Conflict = "There is already an approved rule for the same case and the same first day. Stop it first, or choose another day.";

    private static async Task CheckAsync(ServiceRule r, AppDbContext db)
    {
        Db.Require(r.EffectiveFrom.Year is >= 2000 and <= 2100, "Enter the first day of the rule.");
        decimal?[] values = [r.Commission, r.AgentFee, r.ServiceCharge, r.Discount, r.FromAmount];
        Db.Require(values.All(v => v is null or >= 0), "Amounts can't be negative.");
        Db.Require(values.All(v => v is null || v == decimal.Round(v.Value, 2)), "Use at most two decimals.");
        switch (r.Kind)
        {
            case RuleKind.Agent:
                (r.CustomerId, r.GroupId, r.ServiceCharge, r.Discount, r.FromAmount, r.TargetServiceId) = (null, null, null, null, null, null);
                Db.Require(r.Commission != null || r.AgentFee != null, "Enter the commission or the agent fee. Type 0 if there is none.");
                break;
            case RuleKind.Customer:
                (r.AgentId, r.Commission, r.AgentFee, r.FromAmount, r.TargetServiceId) = (null, null, null, null, null);
                Db.Require(r.CustomerId == null || r.GroupId == null, "Choose a customer or a group, not both.");
                Db.Require(r.ServiceCharge != null || r.Discount != null, "Enter the service charge or the discount. Type 0 if there is none.");
                break;
            case RuleKind.Amount:
                (r.AgentId, r.CustomerId, r.GroupId, r.Commission, r.AgentFee, r.ServiceCharge, r.Discount) = (null, null, null, null, null, null, null);
                Db.Require(r.FromAmount != null && r.TargetServiceId != null, "Enter the amount and choose the service it counts as.");
                break;
            default: throw new BusinessRuleException("Unknown kind of rule.");
        }
        Db.Require(!await db.ServiceRules.AnyAsync(x => x.Id != r.Id && x.Status == RuleStatus.Approved && x.Kind == r.Kind && x.ServiceItemId == r.ServiceItemId && x.AgentId == r.AgentId
            && x.CustomerId == r.CustomerId && x.GroupId == r.GroupId && x.FromAmount == r.FromAmount && x.EffectiveFrom == r.EffectiveFrom), Conflict);
    }
}
