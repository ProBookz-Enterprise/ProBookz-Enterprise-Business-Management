using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <param name="Version">The settings version on the person's screen.</param>
public sealed record ProposeInput(JsonObject? Changes, DateOnly? EffectiveFrom, string? Reason, int Version = 0);
/// <param name="AcceptVersion">Approve although other values changed since the request: the settings version whose values the approver saw.</param>
public sealed record DecisionInput(string? Note, int? AcceptVersion = null);

/// <summary>
/// Every settings change becomes a numbered revision with old and new values, person, reason and first day. Money and approval settings need
/// the owner or CFO; a manager can ask for them. A change never touches saved entries or invoices.
/// A change is approved as "from this value to that value". When the value is another one on the first day, nothing is applied: the change gets the
/// status "conflict" and the owner or CFO decides again (GAP-096).
/// </summary>
public sealed class SettingsService(AppDbContext db, ITenantContext tenant)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Settings that decide amounts, tax or who approves.</summary>
    public static readonly HashSet<string> Protected =
    [
        "vatRate", "vatInclusive", "vatQuarterEndMonth", "claimInputVat", "currency", "trn", "approvals", "twoPeople", "creditWarnPercent", "hideUnapproved", "autoRules", "bankName", "bankAccount", "iban",
        "defaultServiceCharge", "defaultAgentCommission", "defaultAgentFee", "defaultCommissionSettlement",
    ];
    /// <summary>Not a setting the user edits here.</summary>
    private static readonly HashSet<string> NotEditable = ["tenantId", "version", "openingDate"];
    /// <summary>What an issued document keeps from its own day.</summary>
    private static readonly string[] DocumentFields = ["businessName", "tradeName", "address", "trn", "invoiceHeader", "invoiceFooter", "invoiceTerms", "quotationTerms"];

    public async Task<TenantSettings> SaveAsync(TenantSettings body)
    {
        await using var tx = await db.BeginAsync();
        var s = await LockAsync(db);
        RequireVersion(s, body.Version);
        Check(body);
        var changes = Diff(Node(s), Node(body));
        if (changes.Count == 0) return s;
        RequireNoSwitchOn(changes);
        var locked = changes.Where(c => Protected.Contains(c.Key)).Select(c => c.Key).ToList();
        Db.Require(locked.Count == 0 || Roles.Approvers.Contains(tenant.Role),
            $"Only the owner or CFO can change this: {string.Join(", ", locked.Select(Words))}. You can send the change to them for approval.");
        var now = DateTimeOffset.UtcNow;
        var r = new SettingsRevision { Status = "scheduled", EffectiveFrom = Db.Today(), ProposedBy = tenant.UserId, DecidedBy = tenant.UserId, DecidedAt = now, Changes = changes.ToJsonString() };
        db.SettingsRevisions.Add(r);
        await ApplyAsync(db, s, r);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return s;
    }

    public async Task<SettingsRevision> ProposeAsync(ProposeInput input)
    {
        var from = input.EffectiveFrom ?? Db.Today();
        Db.Require(from >= Db.Today(), "The first day can't be in the past.");
        Db.Require(from <= Db.Today().AddYears(2), "The first day is too far away.");
        var reason = input.Reason?.Trim() ?? "";
        Db.Require(reason.Length is >= 3 and <= 300, "Enter a reason.");
        await using var tx = await db.BeginAsync();
        var s = await LockAsync(db);
        RequireVersion(s, input.Version);
        // what the settings will be on that day, with the changes that are planned before it
        var then = await PlannedAsync(s, from, null);
        var wanted = then.DeepClone().AsObject();
        foreach (var (k, v) in input.Changes ?? [])
        {
            Db.Require(wanted.ContainsKey(k) && !NotEditable.Contains(k), $"Unknown setting: {k}.");
            wanted[k] = v?.DeepClone();
        }
        TenantSettings next;
        try { next = wanted.Deserialize<TenantSettings>(Json)!; } catch (JsonException) { throw new BusinessRuleException("One of the new values is not valid."); }
        Check(next);
        var changes = Diff(then, Node(next));
        Db.Require(changes.Count > 0, "Nothing changes with these values.");
        RequireNoSwitchOn(changes);
        var approver = Roles.Approvers.Contains(tenant.Role);
        var r = new SettingsRevision
        {
            Status = approver ? "scheduled" : "proposed", EffectiveFrom = from, Reason = reason, Changes = changes.ToJsonString(), ProposedBy = tenant.UserId,
            DecidedBy = approver ? tenant.UserId : null, DecidedAt = approver ? DateTimeOffset.UtcNow : null,
        };
        db.SettingsRevisions.Add(r);
        db.AddAudit("added", "SettingsChange", r.Id, new { r.Status, r.EffectiveFrom, r.Reason, changes });
        await FinishAsync(s, r);
        await tx.CommitAsync();
        return r;
    }

    public async Task<SettingsRevision> DecideAsync(Guid id, string decision, string? note, int? acceptVersion = null)
    {
        await using var tx = await db.BeginAsync();
        var s = await LockAsync(db);
        var r = await db.SettingsRevisions.GetAsync(id, "Settings change");
        Db.Require(r.Status == "proposed" || (r.Status == "scheduled" && decision == "cancel") || (r.Status == "conflict" && decision != "reject"), "This change was already decided.");
        r.Status = decision switch { "approve" => "scheduled", "reject" => "rejected", _ => "cancelled" };
        r.DecidedBy = tenant.UserId; r.DecidedAt = DateTimeOffset.UtcNow; r.DecisionNote = note?.Trim() ?? "";
        // an approval that comes late starts today, never in the past
        if (r.Status == "scheduled" && r.EffectiveFrom < Db.Today()) r.EffectiveFrom = Db.Today();
        if (r.Status == "scheduled")
        {
            var changes = JsonNode.Parse(r.Changes)!.AsObject();
            RequireNoSwitchOn(changes);
            var then = await PlannedAsync(s, r.EffectiveFrom, r);
            var other = Conflicts(changes, then);
            if (other.Count > 0)
            {
                Db.Require(acceptVersion == s.Version, $"Since this change was asked for, other values changed: {string.Join(", ", other.Select(k => $"{Words(k)} is now {Show(then[k])}, not {Show(changes[k]!["from"])}"))}. Look at the change again and approve it with the present values, or reject it.");
                foreach (var k in other) changes[k] = new JsonObject { ["from"] = then[k]?.DeepClone(), ["to"] = changes[k]!["to"]?.DeepClone(), ["askedFrom"] = (changes[k]!["askedFrom"] ?? changes[k]!["from"])?.DeepClone() };
                r.Changes = changes.ToJsonString();
            }
        }
        db.AddAudit("modified", "SettingsChange", r.Id, new { r.Status, r.EffectiveFrom, r.DecisionNote, changes = JsonNode.Parse(r.Changes) });
        await FinishAsync(s, r);
        await tx.CommitAsync();
        return r;
    }

    public async Task<object> HistoryAsync()
    {
        var s = await db.SettingsAsync();
        var rows = await db.SettingsRevisions.AsNoTracking().OrderByDescending(r => r.CreatedAt).Take(200).ToListAsync();
        var users = rows.SelectMany(r => new[] { r.ProposedBy, r.DecidedBy }).OfType<Guid>().Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => users.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name);
        // open changes whose old value is not the present one any more: field → the value now
        var now = new Dictionary<Guid, JsonObject>();
        foreach (var r in rows.Where(r => r.Status is "proposed" or "scheduled" or "conflict"))
        {
            var then = await PlannedAsync(s, r.EffectiveFrom < Db.Today() ? Db.Today() : r.EffectiveFrom, r);
            var other = Conflicts(JsonNode.Parse(r.Changes)!.AsObject(), then);
            if (other.Count > 0) now[r.Id] = new JsonObject(other.Select(k => KeyValuePair.Create(k, then[k]?.DeepClone())));
        }
        string who(Guid? id) => id is { } u ? names.GetValueOrDefault(u, "?") : "";
        return new
        {
            version = s.Version, missing = await MissingAsync(s), needApproval = Protected,
            revisions = rows.Select(r => new
            {
                r.Id, r.Version, r.Status, r.EffectiveFrom, changes = JsonNode.Parse(r.Changes), r.Reason, r.DecisionNote, r.CreatedAt, r.DecidedAt, r.AppliedAt,
                proposedBy = who(r.ProposedBy), decidedBy = who(r.DecidedBy), now = now.GetValueOrDefault(r.Id),
            }),
        };
    }

    /// <summary>Settings that are still empty or open, said in words instead of silently using a default.</summary>
    private async Task<List<string>> MissingAsync(TenantSettings s)
    {
        var list = new List<string>();
        if (s.VatRate > 0 && s.Trn.Trim() == "") list.Add("The VAT TRN is empty, but VAT is charged. Tax invoices need it.");
        if (s.Address.Trim() == "") list.Add("The business address is empty. It is printed on invoices.");
        if (s.InvoiceTerms.Trim() == "") list.Add("There are no invoice terms. Invoices are printed without them.");
        if (s.OpeningDate == null) list.Add("No opening date is set. Opening balances start with it.");
        if (!s.AutoRules) list.Add("Automatic service rules are off. Prices, commission and fee are typed by hand.");
        else if (!await db.AuditLogs.AnyAsync(a => a.EntityType == RuleService.Confirmation))
            list.Add("Automatic service rules are on, but nobody recorded who confirmed them. Switch them off and on again in Service rules.");
        if (await db.SettingsRevisions.CountAsync(r => r.Status == "conflict") is > 0 and var n) list.Add($"{n} planned change(s) did not start, because the old value was another one. The owner or CFO decides in the list below.");
        if (!s.Approvals) list.Add("Approvals are off. New entries count at once.");
        return list;
    }

    // ---------- applying ----------

    private async Task FinishAsync(TenantSettings s, SettingsRevision r)
    {
        if (r.Status == "scheduled" && r.EffectiveFrom <= Db.Today()) await ApplyAsync(db, s, r);
        await db.SaveChangesAsync();
        await PlanNextAsync(db);
    }

    /// <summary>Runs on the first request of the day on which an approved change starts (ActiveTenantFilter).</summary>
    public static async Task ApplyDueAsync(AppDbContext db)
    {
        await using var tx = await db.BeginAsync();
        var s = await LockAsync(db);
        foreach (var r in await db.SettingsRevisions.Where(r => r.Status == "scheduled" && r.EffectiveFrom <= Db.Today()).OrderBy(r => r.EffectiveFrom).ThenBy(r => r.CreatedAt).ToListAsync())
        {
            if (Problem(s, r) is { } problem)
            {
                (r.Status, r.DecisionNote) = ("conflict", problem);
                db.AddAudit("modified", "SettingsChange", r.Id, new { r.Status, r.DecisionNote, changes = JsonNode.Parse(r.Changes) });
            }
            else await ApplyAsync(db, s, r);
            await db.SaveChangesAsync();
        }
        await PlanNextAsync(db);
        await tx.CommitAsync();
    }

    private static async Task PlanNextAsync(AppDbContext db)
    {
        var next = await db.SettingsRevisions.Where(r => r.Status == "scheduled").MinAsync(r => (DateOnly?)r.EffectiveFrom);
        await db.Tenants.Where(t => t.Id == db.TenantId).ExecuteUpdateAsync(x => x.SetProperty(t => t.NextSettingsOn, next));
    }

    /// <summary>The service rules are switched on with a recorded confirmation only (<see cref="RuleService.SwitchAsync"/>).</summary>
    public async Task SwitchRulesAsync(bool on, string reason)
    {
        var s = await LockAsync(db);
        Db.Require(s.AutoRules != on, on ? "The automatic rules are already on." : "The automatic rules are already off.");
        var r = new SettingsRevision
        {
            Status = "scheduled", EffectiveFrom = Db.Today(), ProposedBy = tenant.UserId, DecidedBy = tenant.UserId, DecidedAt = DateTimeOffset.UtcNow, Reason = reason,
            Changes = new JsonObject { ["autoRules"] = new JsonObject { ["from"] = !on, ["to"] = on } }.ToJsonString(),
        };
        db.SettingsRevisions.Add(r);
        await ApplyAsync(db, s, r);
        await db.SaveChangesAsync();
    }

    private static void RequireVersion(TenantSettings s, int version) =>
        Db.Require(version == s.Version, "Someone else changed the settings after you opened this page. Reload the page and try again.");

    private static bool SwitchesOn(JsonObject changes) => changes["autoRules"]?["to"]?.GetValueKind() == JsonValueKind.True;
    private static void RequireNoSwitchOn(JsonObject changes) =>
        Db.Require(!SwitchesOn(changes), "Switch the automatic rules on in Service rules. There you enter who confirmed them.");

    /// <summary>The settings on a day: the present ones with the approved changes that start before the given one.</summary>
    private async Task<JsonObject> PlannedAsync(TenantSettings s, DateOnly day, SettingsRevision? before)
    {
        var node = Node(s);
        var created = before?.CreatedAt ?? DateTimeOffset.MaxValue;
        foreach (var r in await db.SettingsRevisions.AsNoTracking().Where(r => r.Status == "scheduled" && (before == null || r.Id != before.Id) && (r.EffectiveFrom < day || (r.EffectiveFrom == day && r.CreatedAt < created)))
            .OrderBy(r => r.EffectiveFrom).ThenBy(r => r.CreatedAt).ToListAsync())
            foreach (var (k, v) in JsonNode.Parse(r.Changes)!.AsObject()) if (node.ContainsKey(k)) node[k] = v?["to"]?.DeepClone();
        return node;
    }

    /// <summary>Fields whose value is neither the one that was seen at the approval nor already the new one.</summary>
    private static List<string> Conflicts(JsonObject changes, JsonObject now) =>
        changes.Where(c => now.ContainsKey(c.Key) && Canon(now[c.Key]) != Canon(c.Value?["from"]) && Canon(now[c.Key]) != Canon(c.Value?["to"])).Select(c => c.Key).ToList();

    /// <summary>Why a planned change can't start as it was approved, or null.</summary>
    private static string? Problem(TenantSettings s, SettingsRevision r)
    {
        var now = Node(s);
        var changes = JsonNode.Parse(r.Changes)!.AsObject();
        if (SwitchesOn(changes) && !s.AutoRules) return "Not started: the automatic rules need a recorded confirmation in Service rules.";
        if (Conflicts(changes, now) is { Count: > 0 } other) return "Not started: " + string.Join(", ", other.Select(k => $"{Words(k)} was {Show(now[k])}, not {Show(changes[k]!["from"])}")) + ".";
        try { Check(Merge(now, changes)); return null; }
        catch (BusinessRuleException e) { return "Not started: " + e.Message; } // a page of the business must open anyway
    }

    private static TenantSettings Merge(JsonObject now, JsonObject changes)
    {
        var next = now.DeepClone().AsObject();
        foreach (var (k, v) in changes) if (next.ContainsKey(k) && !NotEditable.Contains(k)) next[k] = v?["to"]?.DeepClone();
        return next.Deserialize<TenantSettings>(Json)!;
    }

    private static string Show(JsonNode? n) => n switch { null => "empty", JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>() is { Length: > 0 } x ? x : "empty", _ => Canon(n) };

    private static async Task ApplyAsync(AppDbContext db, TenantSettings s, SettingsRevision r)
    {
        var now = Node(s);
        var approved = JsonNode.Parse(r.Changes)!.AsObject();
        var target = Merge(now, approved);
        Check(target);
        // "from" is the value at this moment. It is the approved one, except where the new value was already there; the audit log has the approved list
        var changes = Diff(now, Node(target));
        foreach (var (k, v) in changes) if (approved[k]?["askedFrom"] is { } asked) v!["askedFrom"] = asked.DeepClone();
        Copy(s, target);
        s.Version++;
        r.Changes = changes.ToJsonString(); r.Version = s.Version; r.Status = "applied"; r.AppliedAt = DateTimeOffset.UtcNow;
        db.AddAudit("modified", "Settings", s.TenantId, changes, r.DecidedBy);
        // keep the business name on the tenant (super admin list) in step
        if (await db.Tenants.FirstOrDefaultAsync(x => x.Id == s.TenantId) is { } tn) tn.Name = s.BusinessName;
    }

    /// <summary>After a backup import: the imported settings are one new version, so documents keep them.</summary>
    public static async Task RecordImportAsync(AppDbContext db, TenantSettings s, JsonObject before)
    {
        s.Version = await db.SettingsRevisions.MaxAsync(r => (int?)r.Version) is { } v ? v + 1 : 1;
        var changes = Diff(before, Node(s));
        db.SettingsRevisions.Add(new SettingsRevision { Version = s.Version, Status = "applied", EffectiveFrom = Db.Today(), Reason = "Backup import", Changes = changes.ToJsonString(),
            ProposedBy = db.Tenant.UserId, DecidedBy = db.Tenant.UserId, DecidedAt = DateTimeOffset.UtcNow, AppliedAt = DateTimeOffset.UtcNow });
        db.AddAudit("modified", "Settings", s.TenantId, changes);
    }

    /// <summary>One change of the settings at a time.</summary>
    private static async Task<TenantSettings> LockAsync(AppDbContext db)
    {
        await db.LockBusinessAsync();
        return await db.SettingsAsync();
    }

    // ---------- documents ----------

    /// <summary>
    /// The settings to print on an issued document: business name, address, TRN and wording as they were at issue. A value that was still empty then is
    /// shown as it is now. Phone and bank details are always the present ones, so a customer never pays to a closed account.
    /// </summary>
    public static async Task<TenantSettings> ForDocumentAsync(AppDbContext db, TenantSettings current, int version)
    {
        if (current.Version <= version) return current;
        var old = Node(current);
        foreach (var r in await db.SettingsRevisions.AsNoTracking().Where(r => r.Version > version).OrderByDescending(r => r.Version).ToListAsync())
            foreach (var (k, v) in JsonNode.Parse(r.Changes)!.AsObject())
                if (DocumentFields.Contains(k) && v?["from"]?.ToString() is { } from && from.Trim() != "") old[k] = from;
        return old.Deserialize<TenantSettings>(Json)!;
    }

    // ---------- helpers ----------

    public static JsonObject Node(TenantSettings s) => JsonSerializer.SerializeToNode(s, Json)!.AsObject();

    private static JsonObject Diff(JsonObject from, JsonObject to)
    {
        var d = new JsonObject();
        foreach (var (k, v) in to)
            if (!NotEditable.Contains(k) && Canon(from[k]) != Canon(v)) d[k] = new JsonObject { ["from"] = from[k]?.DeepClone(), ["to"] = v?.DeepClone() };
        return d;
    }

    /// <summary>5 and 5.00 are the same value.</summary>
    private static string Canon(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<decimal>().ToString("0.############") : n?.ToJsonString() ?? "null";

    private static void Copy(TenantSettings s, TenantSettings from)
    {
        foreach (var p in typeof(TenantSettings).GetProperties().Where(p => p.CanWrite && !NotEditable.Contains(JsonNamingPolicy.CamelCase.ConvertName(p.Name)))) p.SetValue(s, p.GetValue(from));
    }

    private static void Check(TenantSettings s)
    {
        Db.Require(s.VatRate is >= 0 and <= 100, "VAT rate must be between 0 and 100.");
        Db.Require(s.VatQuarterEndMonth is >= 1 and <= 12, "Choose the month a VAT quarter ends.");
        s.BusinessName = s.BusinessName?.Trim() ?? "";
        Db.Require(s.BusinessName != "", "Enter the business name.");
        Db.Require(s.Prefixes.Values.All(p => p.Length <= 10), "Number prefixes can be up to 10 characters.");
        Db.Require(s.DefaultServiceCharge >= 0 && s.DefaultAgentCommission >= 0 && s.DefaultAgentFee >= 0, "Default amounts can't be negative.");
        Db.Require(s.CreditWarnPercent is >= 1 and <= 100, "The credit warning must be between 1 and 100 percent of the limit.");
        Db.Require(s.DefaultCommissionSettlement is "deducted" or "deferred", "Choose how the commission of new agents is settled.");
        s.ServiceTypes = Clean(s.ServiceTypes); s.ExpenseCategories = Clean(s.ExpenseCategories);
        s.CompanyDocTypes = Clean(s.CompanyDocTypes); s.EmployeeDocTypes = Clean(s.EmployeeDocTypes);
        s.TrackerDocTypes = Clean(s.TrackerDocTypes); s.TrackerHolderTypes = Clean(s.TrackerHolderTypes);
    }

    private static List<string> Clean(List<string> list) =>
        list.Select(x => x.Trim()).Where(x => x != "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>"vatRate" → "vat rate"</summary>
    private static string Words(string field) => string.Concat(field.Select(c => char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));
}
