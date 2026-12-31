using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <summary>
/// Backup export / import. The export uses the same layout as the offline ProBookz backup file, so one importer reads both:
/// a customer can move from the offline HTML app to the SaaS, or restore a SaaS backup into a fresh business.
/// </summary>
public static class DataEndpoints
{
    private static readonly (string Key, Type Type)[] Collections =
    [
        ("customerGroups", typeof(CustomerGroup)), ("representatives", typeof(Representative)), ("services", typeof(ServiceItem)), ("serviceRules", typeof(ServiceRule)), ("openingBatches", typeof(OpeningBatch)),
        ("departments", typeof(Department)), ("staff", typeof(Staff)), ("agents", typeof(Agent)), ("customers", typeof(Customer)), ("cashBooks", typeof(CashBook)),
        ("owners", typeof(Owner)), ("packages", typeof(Package)), ("enquiries", typeof(Enquiry)), ("invoices", typeof(Invoice)), ("records", typeof(Record)),
        ("entryBatches", typeof(EntryBatch)), ("invoiceVersions", typeof(InvoiceVersion)), ("payments", typeof(Payment)), ("expenses", typeof(Expense)), ("adjustments", typeof(Adjustment)), ("reconciliations", typeof(Reconciliation)),
        ("companies", typeof(Company)), ("cemployees", typeof(CompanyEmployee)), ("tracked", typeof(TrackedDocument)), ("cardStatements", typeof(CardStatement)),
        ("loanDetails", typeof(LoanDetail)), ("bankLines", typeof(BankLine)), ("chqIn", typeof(ChequeIn)), ("chqOut", typeof(ChequeOut)),
        ("officeDocs", typeof(OfficeDocument)), ("renewals", typeof(Renewal)), ("rents", typeof(Rent)), ("bills", typeof(Bill)), ("leave", typeof(Leave)),
        ("attendance", typeof(Attendance)), ("payrollRuns", typeof(PayrollRun)), ("payrollLines", typeof(PayrollLine)), ("reminders", typeof(Reminder)),
        ("staffReminders", typeof(StaffReminder)), ("referralGroups", typeof(ReferralGroup)), ("vatReturns", typeof(VatReturn)),
        ("hubServices", typeof(HubService)), ("hubContacts", typeof(HubContact)),
    ];

    /// <summary>Properties that end in "Id" but hold real values, not references.</summary>
    private static readonly HashSet<string> NotReferences = new(StringComparer.OrdinalIgnoreCase) { "wpsPersonId", "emiratesId", "employerMolId", "hrEmployerMolId" };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new LooseDateOnly(), new LooseNullableDateOnly(), new LooseBool() },
    };

    public static void MapDataEndpoints(this RouteGroupBuilder t)
    {
        var g = t.MapGroup("/data").WithTags("Backup");

        g.MapGet("/export", async (AppDbContext db) =>
        {
            var root = new JsonObject { ["app"] = "probookz-saas", ["exportedAt"] = DateTimeOffset.UtcNow.ToString("O") };
            var settings = await db.SettingsAsync();
            root["settings"] = JsonSerializer.SerializeToNode(settings, Json);
            root["seq"] = JsonSerializer.SerializeToNode(await db.NumberSeries.AsNoTracking().Where(n => n.TenantId == db.TenantId).ToDictionaryAsync(n => n.Series, n => n.NextValue), Json);

            // for reading only: an import starts a new settings history
            root["settingsHistory"] = JsonSerializer.SerializeToNode(await db.SettingsRevisions.AsNoTracking().OrderBy(r => r.CreatedAt).ToListAsync(), Json);

            var lines = await db.InvoiceLines.AsNoTracking().ToListAsync();
            var docs = await db.EntityDocuments.AsNoTracking().ToListAsync();
            foreach (var (key, type) in Collections)
            {
                var list = await Query(db, type);
                var arr = JsonSerializer.SerializeToNode(list, list.GetType(), Json)!.AsArray();
                foreach (var item in arr.OfType<JsonObject>())
                {
                    item.Remove("rowVersion"); // belongs to this database only
                    var id = Guid.Parse(item["id"]!.GetValue<string>());
                    if (key == "invoices") item["lines"] = JsonSerializer.SerializeToNode(lines.Where(l => l.InvoiceId == id).OrderBy(l => l.Position).ToList(), Json);
                    if (key is "companies" or "cemployees")
                        item["documents"] = JsonSerializer.SerializeToNode(docs.Where(d => d.OwnerId == id && d.OwnerType == (key == "companies" ? "company" : "employee")).ToList(), Json);
                }
                root[key] = arr;
            }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true });
            return Results.File(bytes, "application/json", $"probookz-backup-{Db.Today():yyyy-MM-dd}.json");
        }).RequireRoles([Roles.Owner, Roles.Cfo]);

        g.MapPost("/import", async (HttpRequest req, AppDbContext db, ITenantContext tc) =>
        {
            Db.Require(!await db.Records.AnyAsync() && !await db.Invoices.AnyAsync() && !await db.Payments.AnyAsync() && !await db.Expenses.AnyAsync() && !await db.OpeningBatches.AnyAsync(),
                "This business already has data. Import a backup into a new, empty business.");
            JsonObject root;
            try { root = (await JsonNode.ParseAsync(req.Body))?.AsObject() ?? throw new BusinessRuleException("Empty file."); }
            catch (JsonException) { throw new BusinessRuleException("This is not a ProBookz backup file."); }
            Db.Require(root["records"] is JsonArray, "This is not a ProBookz backup file.");

            var ids = new Dictionary<string, Guid>();
            Guid map(string old) => ids.TryGetValue(old, out var g2) ? g2 : ids[old] = Guid.NewGuid();
            Remap(root, map);

            db.CheckReferences = false; // every id was just replaced by a new one, so none can belong to another business
            var counts = new Dictionary<string, int>();
            await using var tx = await db.BeginAsync();

            // the default "Cash" book made at sign-up would duplicate the backup's own cash books
            if (root["cashBooks"] is JsonArray { Count: > 0 })
                db.CashBooks.RemoveRange(await db.CashBooks.Where(c => !db.Records.Any(r => r.CashBookId == c.Id)).ToListAsync());

            var settingsBefore = SettingsService.Node(await db.SettingsAsync());
            if (root["settings"] is JsonObject so) ImportSettings(await db.SettingsAsync(), so);
            // the confirmation of the rules belongs to the other business; here somebody has to confirm them again (GAP-094)
            (await db.SettingsAsync()).AutoRules = false;
            await SettingsService.RecordImportAsync(db, await db.SettingsAsync(), settingsBefore);
            var version = (await db.SettingsAsync()).Version;

            foreach (var (key, type) in Collections)
            {
                if (root[key] is not JsonArray arr) continue;
                var n = 0;
                foreach (var node in arr.OfType<JsonObject>())
                {
                    Prepare(key, node);
                    Clean(node, type);
                    var entity = (TenantEntity)node.Deserialize(type, Json)!;
                    entity.TenantId = tc.TenantId;
                    if (entity.CreatedAt == default) entity.CreatedAt = DateTimeOffset.UtcNow;
                    ToUtc(entity);
                    switch (entity)
                    {
                        case Invoice inv:
                            inv.SettingsVersion = version;
                            foreach (var (l, i) in inv.Lines.Select((l, i) => (l, i))) { l.TenantId = tc.TenantId; l.InvoiceId = inv.Id; l.Position = i; if (l.Id == Guid.Empty) l.Id = Guid.NewGuid(); }
                            break;
                        case Payment p:
                            foreach (var a in p.Allocations) { a.TenantId = tc.TenantId; a.PaymentId = p.Id; if (a.Id == Guid.Empty) a.Id = Guid.NewGuid(); }
                            break;
                        case Record r:
                            if (r.InvoiceId != null) r.Kind = RecordKind.InvoiceLine;
                            r.ManagerApprovedBy = r.FinalApprovedBy = r.RejectedBy = null;
                            break;
                        // people of the old business are not people of this one
                        case OpeningBatch ob: ob.SavedBy = null; break;
                        case EntryBatch eb: eb.SavedBy = null; break;
                        case InvoiceVersion iv: iv.SavedBy = null; break;
                        case ServiceRule sr: sr.DecidedBy = null; break;
                        case Reminder rem:
                            rem.UserId = null;
                            break;
                    }
                    if (key is "companies" or "cemployees" && node["documents"] is JsonArray docs)
                        foreach (var d in docs.OfType<JsonObject>())
                        {
                            Clean(d, typeof(EntityDocument));
                            var doc = d.Deserialize<EntityDocument>(Json)!;
                            ToUtc(doc);
                            doc.TenantId = tc.TenantId; doc.OwnerId = entity.Id; doc.OwnerType = key == "companies" ? "company" : "employee";
                            if (doc.Id == Guid.Empty) doc.Id = Guid.NewGuid();
                            db.EntityDocuments.Add(doc);
                        }
                    db.Add(entity);
                    n++;
                }
                counts[key] = n;
            }

            if (root["seq"] is JsonObject seq)
                foreach (var (series, value) in seq)
                    if (value is JsonValue v && v.TryGetValue<int>(out var last))
                    {
                        var ns = await db.NumberSeries.FirstOrDefaultAsync(x => x.TenantId == tc.TenantId && x.Series == series);
                        if (ns == null) db.NumberSeries.Add(new NumberSeries { TenantId = tc.TenantId, Series = series, NextValue = last });
                        else ns.NextValue = Math.Max(ns.NextValue, last);
                    }

            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(new { imported = counts.Where(c => c.Value > 0).ToDictionary() });
        }).RequireRoles([Roles.Owner]).DisableAntiforgery();
    }

    /// <summary>PostgreSQL timestamptz only accepts UTC offsets.</summary>
    private static void ToUtc(object entity)
    {
        foreach (var p in entity.GetType().GetProperties().Where(p => p.CanWrite))
        {
            if (p.PropertyType == typeof(DateTimeOffset)) p.SetValue(entity, ((DateTimeOffset)p.GetValue(entity)!).ToUniversalTime());
            else if (p.PropertyType == typeof(DateTimeOffset?) && p.GetValue(entity) is DateTimeOffset d) p.SetValue(entity, d.ToUniversalTime());
        }
    }

    private static async Task<object> Query(AppDbContext db, Type type)
    {
        var method = typeof(DataEndpoints).GetMethod(nameof(QueryOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.MakeGenericMethod(type);
        return await (Task<object>)method.Invoke(null, [db])!;
    }

    private static async Task<object> QueryOf<T>(AppDbContext db) where T : class => await db.Set<T>().AsNoTracking().ToListAsync();

    /// <summary>Gives every id a new Guid (consistently), so a backup can be loaded next to other businesses' data.</summary>
    private static void Remap(JsonNode? node, Func<string, Guid> map)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (name, value) in o.ToList())
                {
                    var isRef = (name == "id" || name.EndsWith("Id")) && !NotReferences.Contains(name);
                    var isRefList = name.EndsWith("Ids");
                    if (isRef && value is JsonValue v && v.TryGetValue<string>(out var s))
                        o[name] = s == "" ? null : map(s).ToString();
                    else if (isRefList && value is JsonArray a)
                        o[name] = new JsonArray(a.Select(x => x is JsonValue xv && xv.TryGetValue<string>(out var xs) && xs != "" ? (JsonNode)JsonValue.Create(map(xs).ToString()) : null).Where(x => x != null).ToArray());
                    else Remap(value, map);
                }
                break;
            case JsonArray arr:
                foreach (var item in arr) Remap(item, map);
                break;
        }
    }

    /// <summary>Renames offline field names to the SaaS ones and drops nulls so defaults apply.</summary>
    private static void Prepare(string key, JsonObject o)
    {
        foreach (var (name, value) in o.ToList()) if (value is null) o.Remove(name);
        if (key == "records" && o["lineId"] is { } lid && o["invoiceLineId"] is null) { o.Remove("lineId"); o["invoiceLineId"] = lid; }
        if (key == "payments" && o["allocations"] is JsonArray allocs)
            foreach (var a in allocs.OfType<JsonObject>())
                if (a["targetId"] is null && a["id"] is { } target) { a.Remove("id"); a["targetId"] = target.DeepClone(); }
        if (key == "invoices" && o["lines"] is JsonArray lines)
            foreach (var l in lines.OfType<JsonObject>()) foreach (var (n, v) in l.ToList()) if (v is null) l.Remove(n);
        foreach (var nested in new[] { "steps", "moves", "replies", "rows" })
            if (o[nested] is JsonArray na) foreach (var x in na.OfType<JsonObject>()) foreach (var (n, v) in x.ToList()) if (v is null) x.Remove(n);
        o.Remove("documents");
    }

    /// <summary>Drops values that can't fill the target property ("" for a number/date/id, nulls, non-Guid ids), so defaults apply.</summary>
    private static void Clean(JsonObject o, Type type)
    {
        var props = type.GetProperties().ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in o.ToList())
        {
            if (value is null) { o.Remove(name); continue; }
            if (!props.TryGetValue(name, out var prop)) { if (name != "documents") o.Remove(name); continue; }
            var pt = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
            if (value is JsonValue v && v.TryGetValue<string>(out var s))
            {
                if (pt == typeof(string)) continue;
                if (s.Trim() == "" || (pt == typeof(Guid) && !Guid.TryParse(s, out _))) { o.Remove(name); continue; }
                if ((pt == typeof(decimal) || pt == typeof(int) || pt == typeof(long)) && !decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out _)) o.Remove(name);
            }
            else if (pt == typeof(string) && value is JsonValue nv) o[name] = nv.ToString();
            else if (pt == typeof(int) && value is JsonValue iv && iv.TryGetValue<decimal>(out var dv)) o[name] = (int)Math.Round(dv);
            else if (value is JsonArray arr && pt.IsGenericType && pt.GetGenericArguments()[0] is { IsClass: true } et && et != typeof(string))
                foreach (var item in arr.OfType<JsonObject>()) Clean(item, et);
        }
    }

    private static void ImportSettings(TenantSettings s, JsonObject so)
    {
        foreach (var (n, v) in so.ToList()) if (v is null) so.Remove(n);
        var hr = so["hr"] as JsonObject;
        so.Remove("hr");
        Clean(so, typeof(TenantSettings));
        var incoming = so.Deserialize<TenantSettings>(Json)!;
        var (tenantId, version) = (s.TenantId, s.Version);
        foreach (var p in typeof(TenantSettings).GetProperties().Where(p => p.CanWrite && so.ContainsKey(JsonNamingPolicy.CamelCase.ConvertName(p.Name))))
            p.SetValue(s, p.GetValue(incoming));
        (s.TenantId, s.Version) = (tenantId, version);
        if (!s.ExpenseCategories.Contains("Staff commission")) s.ExpenseCategories.Insert(Math.Max(0, s.ExpenseCategories.Count - 1), "Staff commission");
        if (hr == null) return;
        decimal dec(string k, decimal d) => hr[k] is JsonValue v && decimal.TryParse(v.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var x) ? x : d;
        s.HrEmployerMolId = hr["employerMolId"]?.ToString() ?? s.HrEmployerMolId;
        s.HrEmployerBankRouting = hr["employerBankRouting"]?.ToString() ?? s.HrEmployerBankRouting;
        s.HrLeaveNoticeDays = (int)dec("leaveNoticeDays", s.HrLeaveNoticeDays);
        s.HrMaxOnLeave = (int)dec("maxOnLeave", s.HrMaxOnLeave);
        s.HrRounding = dec("rounding", s.HrRounding);
        s.HrOvertimeRate = dec("overtimeRate", s.HrOvertimeRate);
        s.HrWorkHoursPerDay = dec("workHoursPerDay", s.HrWorkHoursPerDay);
    }

    // ---- lenient converters: the offline app stores "" for empty dates and sometimes "true"/"1" for flags ----
    private sealed class LooseDateOnly : JsonConverter<DateOnly>
    {
        public override DateOnly Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) =>
            r.TokenType == JsonTokenType.String && r.GetString() is { Length: >= 10 } s && DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", out var d) ? d : default;
        public override void Write(Utf8JsonWriter w, DateOnly v, JsonSerializerOptions o) => w.WriteStringValue(v.ToString("yyyy-MM-dd"));
    }

    private sealed class LooseNullableDateOnly : JsonConverter<DateOnly?>
    {
        public override bool HandleNull => true;
        public override DateOnly? Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) =>
            r.TokenType == JsonTokenType.String && r.GetString() is { Length: >= 10 } s && DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", out var d) ? d : null;
        public override void Write(Utf8JsonWriter w, DateOnly? v, JsonSerializerOptions o)
        {
            if (v is { } d) w.WriteStringValue(d.ToString("yyyy-MM-dd")); else w.WriteNullValue();
        }
    }

    private sealed class LooseBool : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => r.TokenType switch
        {
            JsonTokenType.True => true,
            JsonTokenType.False => false,
            JsonTokenType.Number => r.GetDecimal() != 0,
            JsonTokenType.String => r.GetString() is "true" or "1" or "yes" or "on",
            _ => false,
        };
        public override void Write(Utf8JsonWriter w, bool v, JsonSerializerOptions o) => w.WriteBooleanValue(v);
    }
}
