using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Api.Features;

/// <param name="Unknown">What the imported file says and nobody could find in the lists, so the row waits instead of losing it.</param>
/// <param name="Given">The person started this row, also when nothing of it is left here, such as only an unticked VAT box. A row that was started is never skipped.</param>
/// <param name="Repeat">The person looked at it: this row is a second job, not the same one again.</param>
public sealed record BulkRow(DateOnly? Date, Guid? CustomerId, string? Application, string? ApplicationNo, decimal Amount, Guid? CashBookId, Guid? AgentId,
    decimal CusDiscount, decimal ServiceCharge, decimal AgentCommission, decimal AgentFee, Guid? StaffId, bool Vat, string? OverrideReason = null, Guid? BeneficiaryId = null, bool Repeat = false, string? Unknown = null, bool Given = false);
/// <param name="OnlyGood">Save the rows without a problem and give the others back. Otherwise one wrong row stops everything.</param>
/// <param name="Original">The imported file as text, kept for downloading.</param>
public sealed record BulkInput(List<BulkRow>? Rows, bool OnlyGood = false, string? Name = null, string? Original = null, string? CreditReason = null);
/// <summary>State: ok (saved after saving) | error | repeat.</summary>
public sealed record BulkRowResult(int Row, string State, string TxnNo, List<string> Problems, List<string> Warnings, decimal CustomerTotal, decimal Vat, decimal? Profit);
public sealed record BulkCredit(Guid CustomerId, string Name, string State, decimal Owes, decimal After, decimal? Limit, string Message, bool MayPass);

/// <summary>
/// Bulk entry: check, preview and save. Preview and saving use the same check. Every row that was sent comes back with its result, so no row can
/// disappear, and a row that looks like one that is already saved waits until the person says it is a second job.
/// </summary>
public sealed class BulkService(AppDbContext db, NumberService numbers, RuleService rules, CreditService credit, ITenantContext tenant)
{
    public const int MaxRows = 1000;

    private sealed class Line(int row, BulkRow input)
    {
        public int Row => row;
        public BulkRow Input => input;
        public Record? Record;
        public string State = "ok";
        public string? Code;
        public readonly List<string> Problems = [], Warnings = [];
        public void Fail(string problem) { Problems.Add(problem); State = "error"; }
    }

    /// <summary>A blank line of the table. One filled field is enough to make it a row that must be saved or come back with its problem (GAP-003).</summary>
    private static bool Empty(BulkRow r) => !r.Given && r.Date == null && r.CustomerId == null && r.CashBookId == null && r.AgentId == null && r.StaffId == null && r.BeneficiaryId == null && string.IsNullOrWhiteSpace(r.Application) && string.IsNullOrWhiteSpace(r.ApplicationNo) && r.Amount == 0 && r.ServiceCharge == 0 && r.CusDiscount == 0 && r.AgentCommission == 0 && r.AgentFee == 0 && string.IsNullOrWhiteSpace(r.Unknown);

    private async Task<(List<Line> Lines, Ledger? Books)> CheckAsync(List<BulkRow> rows, bool findRepeats)
    {
        Db.Require(rows.Count <= MaxRows, $"Save up to {MaxRows} rows at a time.");
        var settings = await db.SettingsAsync();
        // first the lock, then the look at what is already saved: two people who send the same rows at the same moment can't both pass
        var books = await credit.LockAsync(rows.Select(r => r.CustomerId).OfType<Guid>());
        var customers = await db.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id);
        var agents = await db.Agents.AsNoTracking().ToDictionaryAsync(a => a.Id);
        var cash = await db.CashBooks.AsNoTracking().ToDictionaryAsync(c => c.Id);
        var staff = await db.Staff.AsNoTracking().ToDictionaryAsync(s => s.Id);
        var packages = (await db.Packages.AsNoTracking().Select(p => p.Name).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var employees = new Dictionary<(Guid, Guid?), string?>();

        var lines = rows.Select((r, i) => new Line(i + 1, r)).Where(l => !Empty(l.Input)).ToList();
        foreach (var l in lines)
        {
            var r = l.Input;
            if (!string.IsNullOrWhiteSpace(r.Unknown)) l.Fail($"Not found or not clear: {r.Unknown.Trim()}.");
            if (r.Date is not { Year: >= 2000 and <= 2100 }) l.Fail("Enter the date.");
            var customer = r.CustomerId is { } cid ? customers.GetValueOrDefault(cid) : null;
            if (r.CustomerId == null) l.Fail("Choose the customer.");
            else if (customer == null) l.Fail("The selected customer was not found.");
            else if (customer.ArchivedAt != null) l.Fail($"{customer.Name} is archived. Restore it or choose another customer.");
            Used(l, r.AgentId, agents, "agent", a => a.Name, a => a.ArchivedAt != null);
            Used(l, r.CashBookId, cash, "cash book", c => c.Name, c => c.ArchivedAt != null);
            if (r.StaffId is { } sid) { if (!staff.TryGetValue(sid, out var s)) l.Fail("The selected staff member was not found."); else if (s.Status == "left") l.Fail($"{s.Name} has left. Choose another staff member."); }
            if (r.AgentId == null && r.CashBookId is { } b && cash.GetValueOrDefault(b) is { IsServiceAgentCard: true } card) l.Fail($"{card.Name} is an agent's card. Choose the agent, so that the amount we owe is saved.");
            if (r.BeneficiaryId is { } e)
            {
                if (!employees.TryGetValue((e, r.CustomerId), out var no)) employees[(e, r.CustomerId)] = no = await PeopleRules.EmployeeProblemAsync(db, e, r.CustomerId);
                if (no != null) l.Fail(no);
            }

            var name = r.Application?.Trim() ?? "";
            var rec = new Record
            {
                Kind = RecordKind.Entry, Date = r.Date ?? default, CustomerId = r.CustomerId, StaffId = r.StaffId, Application = name == "" ? "Service" : name, ApplicationNo = r.ApplicationNo?.Trim() ?? "",
                Amount = R2(r.Amount), CashBookId = r.CashBookId, AgentId = r.AgentId, CusDiscount = R2(r.CusDiscount), ServiceCharge = R2(r.ServiceCharge), BeneficiaryId = r.BeneficiaryId,
                VatAmount = r.Vat && customer?.VatApplicable == true ? R2((R2(r.ServiceCharge) - R2(r.CusDiscount)) * settings.VatRate / 100) : 0,
                AgentCommission = R2(r.AgentCommission), AgentFee = R2(r.AgentFee), Status = Db.NewStatus(settings),
            };
            l.Record = rec;
            if (EntryRules.Problem(rec, null) is { } wrong) l.Fail(wrong);
            if (settings.AutoRules && customer != null && r.Date != null)
                try { await rules.ApplyAsync(rec, rec.Application, rec.ServiceCharge, rec.CusDiscount, r.OverrideReason); } catch (BusinessRuleException ex) { l.Fail(ex.Message); }
            // a customer, a number or a day alone is not a job yet; saving it would make an entry of 0.00 that nobody meant
            if (name == "" && rec is { Amount: 0, ServiceCharge: 0, CusDiscount: 0, AgentCommission: 0, AgentFee: 0 }) l.Fail("Enter the service or an amount.");
            else if (name == "") l.Warnings.Add("No service was given; it is saved as “Service”.");
            if (rec.AgentId == null && (rec.AgentCommission != 0 || rec.AgentFee != 0)) l.Warnings.Add("There is a commission or agent fee, but no agent.");
            if (Ledger.Profit(rec) < -0.005m) l.Warnings.Add($"This job loses {-Ledger.Profit(rec):N2}.");
            if (packages.Contains(name)) l.Warnings.Add("This is the name of a package. Bulk entry saves it as one line; use Quick entry to add all its steps.");
        }
        if (findRepeats) await FindRepeatsAsync(lines);

        // the limit counts all good rows of a customer together: all of them are saved or none
        if (books != null)
            foreach (var g in lines.Where(l => l.State == "ok").GroupBy(l => l.Input.CustomerId!.Value).ToList())
            {
                var extra = CreditService.Owed(books, g.Select(l => l.Record!), g.Key);
                if (extra < 0) continue;
                var s = books.CreditStatus(g.Key, extra);
                if (credit.Problem(s) is { } no) foreach (var l in g) { l.Fail(no); l.Code = s.State == "hold" ? "credit_hold" : "credit_block"; }
                else if (s.Message != "") foreach (var l in g) l.Warnings.Add(s.Message);
            }
        return (lines, books);

        void Used<T>(Line l, Guid? id, Dictionary<Guid, T> list, string what, Func<T, string> label, Func<T, bool> archived)
        {
            if (id is not { } x) return;
            if (!list.TryGetValue(x, out var v)) l.Fail($"The selected {what} was not found.");
            else if (archived(v)) l.Fail($"{label(v)} is archived. Restore it or choose another {what}.");
        }
    }

    /// <summary>
    /// The same job again: same customer, service and application number; without a number everything must be the same, also the day and the amounts.
    /// Compared with the rows above it and with everything saved that is not rejected or deleted.
    /// </summary>
    private async Task FindRepeatsAsync(List<Line> lines)
    {
        static string key(Record r) => r.ApplicationNo.Trim() is { Length: > 0 } no
            ? $"{r.CustomerId}|{ServiceRules.Key(r.Application)}|{no.ToLowerInvariant()}"
            : $"{r.CustomerId}|{ServiceRules.Key(r.Application)}||{r.Date:yyyyMMdd}|{r.Amount:0.00}|{r.ServiceCharge:0.00}|{r.CusDiscount:0.00}|{r.AgentCommission:0.00}|{r.AgentFee:0.00}|{r.AgentId}|{r.CashBookId}|{r.BeneficiaryId}";
        var ids = lines.Select(l => l.Input.CustomerId).OfType<Guid>().Distinct().ToList();
        var saved = new Dictionary<string, string>();
        foreach (var r in await db.Records.AsNoTracking().Where(r => r.CustomerId != null && ids.Contains(r.CustomerId.Value) && r.Status != RecordStatus.Rejected).ToListAsync()) saved.TryAdd(key(r), r.TxnNo);
        var above = new Dictionary<string, int>();
        foreach (var l in lines.Where(l => l.State == "ok"))
        {
            var k = key(l.Record!);
            var same = saved.TryGetValue(k, out var no) ? $"This job is already saved as {no}." : above.TryGetValue(k, out var row) ? $"This is the same job as row {row}." : null;
            above.TryAdd(k, l.Row);
            if (same == null) continue;
            if (l.Input.Repeat) l.Warnings.Add(same);
            else { l.Problems.Add(same); l.State = "repeat"; }
        }
    }

    private BulkRowResult Result(Line l, Ledger? books) => new(l.Row, l.State, l.Record?.TxnNo ?? "", l.Problems, l.Warnings,
        l.Record is { } r ? R2(r.ServiceCharge - r.CusDiscount + r.VatAmount + (_customerCards.Contains(r.CashBookId ?? Guid.Empty) ? 0 : r.Amount)) : 0, l.Record?.VatAmount ?? 0,
        l.Record is { } p && Roles.Finance.Contains(tenant.Role) ? R2(Ledger.Profit(p)) : null);
    private HashSet<Guid> _customerCards = [];

    /// <summary>Checks everything and saves nothing.</summary>
    public async Task<object> PreviewAsync(BulkInput input)
    {
        await using var tx = await db.BeginAsync();
        credit.Reason = input.CreditReason;
        var (lines, books) = await CheckAsync(input.Rows ?? [], findRepeats: true);
        _customerCards = (await db.CashBooks.Where(c => c.IsCustomerCard).Select(c => c.Id).ToListAsync()).ToHashSet();
        var names = await db.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
        var credits = books == null ? [] : lines.Where(l => l.Record is { CustomerId: not null } && (l.State == "ok" || l.Code != null)).GroupBy(l => l.Record!.CustomerId!.Value)
            .Select(g => (g.Key, S: books.CreditStatus(g.Key, CreditService.Owed(books, g.Select(l => l.Record!), g.Key)))).Where(x => x.S.State is not ("none" or "ok"))
            .Select(x => new BulkCredit(x.Key, names.GetValueOrDefault(x.Key, ""), x.S.State, x.S.Owes, x.S.After, x.S.Limit, x.S.Message, CreditService.MayPass(x.S, tenant.Role))).ToList();
        var good = lines.Where(l => l.State == "ok").ToList();
        var results = lines.Select(l => Result(l, books)).ToList();
        return new
        {
            rows = results, credit = credits,
            totals = new
            {
                sent = lines.Count, good = good.Count, errors = lines.Count(l => l.State == "error"), repeats = lines.Count(l => l.State == "repeat"),
                amount = good.Sum(l => l.Record!.Amount), serviceCharge = good.Sum(l => l.Record!.ServiceCharge), vat = good.Sum(l => l.Record!.VatAmount),
                customerTotal = results.Where(r => r.State == "ok").Sum(r => r.CustomerTotal),
            },
        };
    }

    /// <param name="findRepeats">False only for the old call without a preview, which has no way to answer the question.</param>
    public async Task<(EntryBatch Batch, List<BulkRowResult> Rows)> SaveAsync(BulkInput input, bool findRepeats)
    {
        Db.Require((input.Original?.Length ?? 0) <= 2_000_000, "The file is too large.");
        await using var tx = await db.BeginAsync();
        credit.Reason = input.CreditReason;
        var (lines, books) = await CheckAsync(input.Rows ?? [], findRepeats);
        Db.Require(lines.Count > 0, "Nothing to save — fill at least one row.");
        var good = lines.Where(l => l.State == "ok").ToList();
        if ((!input.OnlyGood || good.Count == 0) && lines.FirstOrDefault(l => l.State != "ok") is { } bad)
            throw new BusinessRuleException(bad.Code != null ? bad.Problems[0] : $"Row {bad.Row}: {string.Join(" ", bad.Problems)}", bad.Code);

        if (books != null)
            foreach (var g in good.GroupBy(l => l.Record!.CustomerId!.Value)) credit.Require(books, g.Key, CreditService.Owed(books, g.Select(l => l.Record!), g.Key)); // and writes the audit row

        var user = await db.Users.AsNoTracking().Where(u => u.Id == tenant.UserId).Select(u => u.Name).FirstOrDefaultAsync() ?? "";
        var batch = new EntryBatch { No = await numbers.NextAsync("BAT"), Name = (input.Name ?? "").Split('/', '\\')[^1].Trim() is { Length: <= 200 } n ? n : "", Source = string.IsNullOrEmpty(input.Original) ? "typed" : "file", Original = input.Original ?? "", Received = lines.Count, Saved = good.Count, SavedBy = tenant.UserId, SavedByName = user };
        db.EntryBatches.Add(batch);
        foreach (var l in good) { l.Record!.TxnNo = await numbers.NextAsync("BILL"); l.Record.BatchId = batch.Id; db.Records.Add(l.Record); }
        var names = await db.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
        batch.Rows = lines.Select(l => new EntryBatchRow
        {
            Row = l.Row, State = l.State == "ok" ? "saved" : l.State, TxnNo = l.Record?.TxnNo ?? "", Problem = string.Join(" ", l.Problems), Date = l.Input.Date?.ToString("yyyy-MM-dd") ?? "",
            Customer = l.Input.CustomerId is { } c ? names.GetValueOrDefault(c, "") : "", Service = l.Input.Application?.Trim() ?? "", ApplicationNo = l.Input.ApplicationNo?.Trim() ?? "",
            Amount = R2(l.Input.Amount), ServiceCharge = R2(l.Input.ServiceCharge), Discount = R2(l.Input.CusDiscount), Commission = R2(l.Input.AgentCommission), AgentFee = R2(l.Input.AgentFee),
        }).ToList();
        db.AddAudit("added", nameof(EntryBatch), batch.Id, new { batch.No, batch.Name, batch.Received, batch.Saved });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        _customerCards = (await db.CashBooks.Where(c => c.IsCustomerCard).Select(c => c.Id).ToListAsync()).ToHashSet();
        foreach (var l in good) l.State = "saved";
        return (batch, lines.Select(l => Result(l, books)).ToList());
    }
}

public static class BulkEndpoints
{
    /// <summary>Mapped inside the daily work group: office roles, saved once.</summary>
    public static void MapBulkEndpoints(this RouteGroupBuilder d)
    {
        // the call from before P04: a plain list, all or nothing
        d.MapPost("/bulk-entry", async (List<BulkRow> rows, BulkService svc) =>
        {
            var (batch, _) = await svc.SaveAsync(new BulkInput(rows), findRepeats: false);
            return Results.Ok(new { saved = batch.Saved, batchId = batch.Id, batchNo = batch.No });
        });
        d.MapPost("/bulk-entry/preview", async (BulkInput input, BulkService svc) => Results.Ok(await svc.PreviewAsync(input)));
        d.MapPost("/bulk-entry/save", async (BulkInput input, BulkService svc) =>
        {
            var (batch, rows) = await svc.SaveAsync(input, findRepeats: true);
            return Results.Ok(new { saved = batch.Saved, batchId = batch.Id, batchNo = batch.No, rows });
        });

        d.MapGet("/bulk-entry/batches", async (bool? archived, AppDbContext db) =>
            Results.Ok(await db.EntryBatches.AsNoTracking().Where(b => (b.ArchivedAt != null) == (archived ?? false)).OrderByDescending(b => b.CreatedAt).Take(500)
                .Select(b => new { b.Id, b.No, b.Name, b.Source, b.CreatedAt, b.Received, b.Saved, b.SavedByName, b.ArchivedAt, b.ArchiveReason, size = b.Original.Length }).ToListAsync()));

        d.MapGet("/bulk-entry/batches/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            var b = await db.EntryBatches.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (b == null) return Results.NotFound();
            // what became of the saved rows since then; a deleted one is counted too
            var now = await db.Records.IgnoreQueryFilters().AsNoTracking().Where(r => r.TenantId == db.TenantId && r.BatchId == id).Select(r => new { r.Status, Deleted = r.DeletedAt != null }).ToListAsync();
            return Results.Ok(new
            {
                b.Id, b.No, b.Name, b.Source, b.CreatedAt, b.Received, b.Saved, b.SavedByName, b.ArchivedAt, b.ArchiveReason, size = b.Original.Length, rows = b.Rows.OrderBy(r => r.Row),
                entries = new { counted = now.Count(r => !r.Deleted && r.Status != RecordStatus.Rejected), rejected = now.Count(r => !r.Deleted && r.Status == RecordStatus.Rejected), deleted = now.Count(r => r.Deleted) },
            });
        });

        d.MapGet("/bulk-entry/batches/{id:guid}/file", async (Guid id, string? what, AppDbContext db) =>
        {
            var b = await db.EntryBatches.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (b == null) return Results.NotFound();
            if (what == "original")
            {
                Db.Require(b.Original != "", "These rows were typed, so there is no file.");
                return Results.File(System.Text.Encoding.UTF8.GetBytes(b.Original), "text/csv", $"{b.No}-original.csv");
            }
            return Csv.File($"{b.No}-result.csv", "Row,Result,No,Problem,Date,Customer,Service,Application no,Govt fee,Service charge,Discount,Commission,Agent fee",
                b.Rows.OrderBy(r => r.Row).Select(r => Csv.Line(r.Row, r.State, r.TxnNo, r.Problem, r.Date, r.Customer, r.Service, r.ApplicationNo, r.Amount, r.ServiceCharge, r.Discount, r.Commission, r.AgentFee)));
        });

        // there is no delete: archiving only hides the batch from the list, the entries stay as they are
        d.MapPost("/bulk-entry/batches/{id:guid}/archive", async (Guid id, Crud.ArchiveInput input, AppDbContext db) =>
        {
            var b = await db.EntryBatches.GetAsync(id, "Batch");
            Db.Require((b.ArchivedAt == null) == input.Archive, input.Archive ? "This is already archived." : "This is not archived.");
            (b.ArchivedAt, b.ArchiveReason) = input.Archive ? ((DateTimeOffset?)DateTimeOffset.UtcNow, Db.Reason(input.Reason)) : (null, "");
            db.AddAudit(input.Archive ? "archived" : "restored", nameof(EntryBatch), b.Id, new { b.No, reason = b.ArchiveReason });
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRoles(Roles.Managers);
    }
}
