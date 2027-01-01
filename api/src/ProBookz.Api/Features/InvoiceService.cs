using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Api.Features;

public sealed record InvoiceLineInput(Guid? Id, string Description, string? ApplicationNo, decimal Qty, decimal GovFee, decimal ServiceFee, decimal Discount, DateOnly? ExpiryDate, DateOnly? DueDate, Guid? BeneficiaryId = null);
public sealed record InvoiceInput(string Kind, DateOnly Date, Guid? CustomerId, string? WalkIn, Guid? StaffId, bool VatApplicable, bool VatInclusive,
    string? Note, DateOnly? DueDate, Guid? EnquiryId, List<InvoiceLineInput> Lines, decimal Paid = 0, Guid? PaidInto = null, uint? Version = null,
    string? Reason = null, string? CreditReason = null, string? OverrideReason = null);
/// <param name="AcceptTotal">The total the person confirmed, when it is not the total of the quotation any more.</param>
public sealed record ConvertInput(uint? Version = null, decimal? AcceptTotal = null, string? CreditReason = null);
public sealed record QuickEntryInput(DateOnly Date, Guid? CustomerId, string? NewCustomer, Guid? StaffId, string Application, string? ApplicationNo,
    decimal Amount, decimal ServiceCharge, decimal CusDiscount, DateOnly? DueDate, DateOnly? ExpiryDate, bool VatApplicable, bool VatInclusive,
    bool ByAgent, Guid? AgentId, Guid? CashBookId, decimal AgentCommission, decimal AgentFee, bool CompleteNow, decimal Paid, Guid? PaidInto, string? OverrideReason = null,
    Guid? BeneficiaryId = null, string? CreditReason = null);
/// <summary>Invoices, quotations and quick entry — every invoice line becomes a <see cref="Record"/>.</summary>
public sealed class InvoiceService(AppDbContext db, NumberService numbers, MoneyService money, RuleService rules, CreditService credit, ITenantContext tenant)
{
    public async Task<Invoice> CreateAsync(InvoiceInput input, Func<Invoice, List<Record>, Task>? afterRecords = null, Guid? fromQuote = null)
    {
        var settings = await db.SettingsAsync();
        Db.Require(input.Kind is InvoiceKind.Invoice or InvoiceKind.Quotation, "Unknown document kind.");
        var lines = BuildLines(input, settings.VatRate);
        await using var tx = await db.BeginAsync();
        credit.Reason = input.CreditReason;

        var customerId = input.CustomerId;
        if (customerId == null && input.Kind == InvoiceKind.Invoice) customerId = (await WalkInCustomerAsync()).Id;
        var inv = new Invoice
        {
            Kind = input.Kind, Status = input.Kind == InvoiceKind.Invoice ? InvoiceStatus.Open : InvoiceStatus.Draft,
            Date = input.Date, CustomerId = customerId, WalkIn = input.WalkIn?.Trim() ?? "", StaffId = input.StaffId, EnquiryId = input.EnquiryId,
            VatApplicable = input.VatApplicable, VatInclusive = input.VatInclusive && input.VatApplicable, VatRate = settings.VatRate,
            Note = input.Note ?? "", DueDate = input.DueDate, Lines = lines, SettingsVersion = settings.Version,
            FromQuoteId = fromQuote, QuoteClaimId = fromQuote,
        };
        Totals(inv);
        await BillToAsync(inv);
        await RequireEmployeesAsync(inv);
        // quick entry has its own check, and a quotation keeps the price it promised

        var books = inv.Kind == InvoiceKind.Invoice ? await credit.LockAsync([customerId!.Value]) : null;
        inv.No = await numbers.NextAsync(inv.Kind == InvoiceKind.Invoice ? "INV" : "QUO");
        foreach (var l in inv.Lines) l.InvoiceId = inv.Id;
        db.Invoices.Add(inv);
        // quick entry has its own check, and a quotation keeps the price it promised
        var prices = settings.AutoRules && afterRecords == null && fromQuote == null ? await CheckPricesAsync(inv, inv.Lines, input.OverrideReason) : [];
        var recs = inv.Kind == InvoiceKind.Invoice ? await SyncRecordsAsync(inv, settings, prices) : [];
        if (afterRecords != null) await afterRecords(inv, recs);
        if (books != null) credit.Require(books, customerId!.Value, CreditService.Owed(books, recs, customerId.Value));

        if (input.Paid > 0 && inv.Kind == InvoiceKind.Invoice)
        {
            Db.Require(input.PaidInto != null, "Choose the cash book the payment went into.");
            await money.AddPaymentAsync(new PaymentInput(PartyType.Customer, customerId!.Value, PartyType.CashBook, input.PaidInto!.Value,
                R2(input.Paid), inv.Date, "Payment for " + inv.No, [new AllocationInput(inv.Id, Math.Min(R2(input.Paid), inv.Total))]));
        }
        if (input.EnquiryId is { } eid && await db.Enquiries.FirstOrDefaultAsync(e => e.Id == eid) is { } enq)
            enq.Status = inv.Kind == InvoiceKind.Quotation ? "quoted" : "won";

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return inv;
    }

    public async Task<Invoice> UpdateAsync(Guid id, InvoiceInput input)
    {
        var settings = await db.SettingsAsync();
        await using var tx = await db.BeginAsync();
        await LockAsync(id);
        var inv = await db.Invoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id) ?? throw new BusinessRuleException("Invoice not found.");
        Db.Expect(inv, input.Version);
        Db.Require(inv.Status is not (InvoiceStatus.Void or InvoiceStatus.Converted or InvoiceStatus.Closed), $"{inv.No} can't be edited (cancelled, closed or converted).");
        credit.Reason = input.CreditReason;
        await RequireMayChangeEntriesAsync(id, settings);
        // an issued invoice keeps the VAT rate it was issued with (GAP-019); a quotation follows today's rate
        var rate = inv.Kind == InvoiceKind.Invoice ? inv.VatRate : settings.VatRate;
        var newLines = BuildLines(input, rate);
        var was = inv.Lines.ToDictionary(l => l.Id, l => (l.Description, l.Qty, l.GovFee, l.ServiceFee, l.Discount));
        var basis = (inv.Date, inv.CustomerId);
        var before = (await db.Records.AsNoTracking().Where(r => r.InvoiceId == id).ToListAsync(), Customer: inv.CustomerId);

        await KeepVersionAsync(inv, input.Reason);
        inv.Date = input.Date; inv.StaffId = input.StaffId; inv.Note = input.Note ?? ""; inv.DueDate = input.DueDate;
        inv.WalkIn = input.WalkIn?.Trim() ?? "";
        if (input.CustomerId != null || inv.Kind == InvoiceKind.Quotation) inv.CustomerId = input.CustomerId;
        inv.VatApplicable = input.VatApplicable; inv.VatInclusive = input.VatInclusive && input.VatApplicable; inv.VatRate = rate;
        inv.Revision++;
        if (inv.Kind == InvoiceKind.Quotation) await BillToAsync(inv);
        else if (inv.CustomerId != before.Customer) await BillToAgainAsync(inv);

        var keep = newLines.Where(l => inv.Lines.Any(x => x.Id == l.Id)).Select(l => l.Id).ToHashSet();
        foreach (var old in inv.Lines.Where(x => !keep.Contains(x.Id)).ToList()) { inv.Lines.Remove(old); db.InvoiceLines.Remove(old); }
        foreach (var nl in newLines)
        {
            var ex = inv.Lines.FirstOrDefault(x => x.Id == nl.Id);
            // db.Add as well: its id is set already, so EF would take it for a saved row
            if (ex == null) { nl.Id = Guid.NewGuid(); nl.InvoiceId = inv.Id; inv.Lines.Add(nl); db.Add(nl); continue; }
            ex.Position = nl.Position; ex.Description = nl.Description; ex.ApplicationNo = nl.ApplicationNo; ex.Qty = nl.Qty;
            ex.GovFee = nl.GovFee; ex.ServiceFee = nl.ServiceFee; ex.Discount = nl.Discount; ex.ExpiryDate = nl.ExpiryDate; ex.DueDate = nl.DueDate; ex.BeneficiaryId = nl.BeneficiaryId;
        }
        Totals(inv);
        await RequireEmployeesAsync(inv);
        // the rules are asked again only for lines where something they depend on was changed
        var prices = settings.AutoRules ? await CheckPricesAsync(inv, inv.Lines.Where(l => basis != (inv.Date, inv.CustomerId) || !was.TryGetValue(l.Id, out var w) || w != (l.Description, l.Qty, l.GovFee, l.ServiceFee, l.Discount)), input.OverrideReason) : [];
        if (inv.Kind == InvoiceKind.Invoice)
        {
            var recs = await SyncRecordsAsync(inv, settings, prices);
            if (inv.CustomerId is { } cid && await credit.LockAsync([cid]) is { } books
                && CreditService.Owed(books, recs, cid) - CreditService.Owed(books, before.Item1, cid) is > 0 and var extra) credit.Require(books, cid, extra);
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return inv;
    }

    public async Task<Invoice> ConvertAsync(Guid quoteId, ConvertInput input)
    {
        // one transaction with a lock: a second click or a second person waits here and then finds the quotation converted (GAP-013)
        await using var tx = await db.BeginAsync();
        await LockAsync(quoteId);
        var q = await db.Invoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == quoteId) ?? throw new BusinessRuleException("Quotation not found.");
        Db.Expect(q, input.Version); // the customer said yes to the figures on the screen, not to newer ones
        Db.Require(q.Kind == InvoiceKind.Quotation && q.Status == InvoiceStatus.Draft, "Only draft quotations can be converted.");
        var inv = await CreateAsync(new InvoiceInput(InvoiceKind.Invoice, Db.Today(), q.CustomerId, q.WalkIn, q.StaffId, q.VatApplicable, false, q.Note, q.DueDate, q.EnquiryId,
            q.Lines.OrderBy(l => l.Position).Select(l => new InvoiceLineInput(null, l.Description, l.ApplicationNo, l.Qty, l.GovFee, l.ServiceFee, l.Discount, l.ExpiryDate, l.DueDate, l.BeneficiaryId)).ToList(), CreditReason: input.CreditReason), fromQuote: q.Id);
        // the VAT rate can be another one than on the day of the quotation. Then the total is not what the customer accepted.
        if (inv.Total != q.Total && input.AcceptTotal != inv.Total)
            throw new BusinessRuleException($"{q.No} says {q.Total:N2} with {q.VatRate:0.##}% VAT. With today's rate of {inv.VatRate:0.##}% the invoice would be {inv.Total:N2}. Confirm the new total, or edit the quotation first.", "total_changed", inv.Total);
        q.Status = InvoiceStatus.Converted; q.ConvertedToId = inv.Id;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return inv;
    }

    /// <summary>The customer did not accept the quotation. Nothing was posted, so nothing is taken back; the document stays.</summary>
    public async Task<Invoice> CloseQuoteAsync(Guid id, bool close, string? reason, uint? version)
    {
        await using var tx = await db.BeginAsync();
        await LockAsync(id);
        var q = await db.Invoices.GetAsync(id, "Quotation");
        Db.Expect(q, version);
        Db.Require(q.Kind == InvoiceKind.Quotation, "Only a quotation can be closed. Cancel the invoice instead.");
        Db.Require(q.Status == (close ? InvoiceStatus.Draft : InvoiceStatus.Closed), close ? $"{q.No} is already converted, closed or cancelled." : $"{q.No} is not closed.");
        var why = close ? Db.Reason(reason, "Enter why the customer did not accept it.") : "";
        (q.Status, q.ClosedAt, q.StatusReason) = close ? (InvoiceStatus.Closed, (DateTimeOffset?)DateTimeOffset.UtcNow, why) : (InvoiceStatus.Draft, null, "");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return q;
    }

    public async Task VoidAsync(Guid id, string? reason, uint? version)
    {
        await using var tx = await db.BeginAsync();
        await LockAsync(id);
        var inv = await db.Invoices.GetAsync(id, "Invoice");
        Db.Expect(inv, Db.Seen(version));
        Db.Require(inv.Status is not (InvoiceStatus.Void or InvoiceStatus.Converted), "Already cancelled or converted.");
        if (inv.Kind == InvoiceKind.Invoice)
            Db.Require(!await db.PaymentAllocations.AnyAsync(a => a.TargetId == id && db.Payments.Any(p => p.Id == a.PaymentId)),
                "This invoice has payments linked to it. Delete or move those payments first.");
        // cancelling takes back an approval, so it needs who may give that approval
        var lines = await db.Records.Where(r => r.InvoiceId == id).ToListAsync();
        if ((await db.SettingsAsync()).Approvals && lines.Any(r => r.Status == RecordStatus.CfoApproved))
            Db.Require(Roles.Approvers.Contains(tenant.Role), $"{inv.No} has entries with the final approval. Only the owner or CFO can cancel it.");
        inv.StatusReason = Db.Reason(reason);
        inv.Status = InvoiceStatus.Void; inv.VoidedAt = DateTimeOffset.UtcNow;
        foreach (var r in lines) r.DeletedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task<Invoice> QuickEntryAsync(QuickEntryInput q)
    {
        var settings = await db.SettingsAsync();
        Db.Require(q.Application.Trim() != "", "Enter the service.");
        var customerId = q.CustomerId;
        if (customerId == null && !string.IsNullOrWhiteSpace(q.NewCustomer))
        {
            var name = q.NewCustomer.Trim();
            var ex = await db.Customers.FirstOrDefaultAsync(c => c.Name.ToLower() == name.ToLower());
            if (ex == null)
            {
                await using var tx = await db.BeginAsync();
                await db.LockBusinessAsync(); // the same name can be in a list of opening balances that is being saved now
                ex = await db.Customers.FirstOrDefaultAsync(c => c.Name.ToLower() == name.ToLower());
                if (ex == null) { ex = new Customer { Name = name }; db.Customers.Add(ex); await db.SaveChangesAsync(); }
                await tx.CommitAsync();
            }
            customerId = ex.Id;
        }
        var pkg = await db.Packages.FirstOrDefaultAsync(p => p.Name.ToLower() == q.Application.Trim().ToLower());
        var lines = pkg != null
            ? pkg.Steps.Select(s => new InvoiceLineInput(null, s.Description, q.ApplicationNo, 1, s.GovFee, s.ServiceCharge, 0, null, q.DueDate, q.BeneficiaryId)).ToList()
            : [new InvoiceLineInput(null, q.Application.Trim(), q.ApplicationNo, 1, q.Amount, q.ServiceCharge, q.CusDiscount, q.ExpiryDate, q.DueDate, q.BeneficiaryId)];
        var input = new InvoiceInput(InvoiceKind.Invoice, q.Date, customerId, null, q.StaffId, q.VatApplicable, q.VatInclusive && pkg == null,
            pkg != null ? "Package: " + pkg.Name : "", q.DueDate, null, lines, q.Paid, q.PaidInto, CreditReason: q.CreditReason);
        return await CreateAsync(input, async (inv, recs) =>
        {
            for (var k = 0; k < recs.Count; k++)
            {
                var r = recs[k];
                r.AgentId = q.ByAgent ? q.AgentId : null;
                r.CashBookId = q.CashBookId;
                r.AgentCommission = k == 0 ? R2(q.AgentCommission) : 0;
                r.AgentFee = k == 0 ? R2(q.AgentFee) : 0;
                r.WorkStatus = q.CompleteNow ? WorkStatus.Completed : WorkStatus.Pending;
                r.CompletedOn = q.CompleteNow ? inv.Date : null;
                if (!settings.AutoRules) continue;
                if (pkg != null && string.IsNullOrWhiteSpace(q.OverrideReason))
                {
                    // a package has one form for all its steps, so each step takes its own commission and fee from the rules
                    var a = await rules.ResolveAsync(r.Application, r.Amount, r.Date, r.AgentId, r.CustomerId);
                    Db.Require(a.Discount is null or 0, $"The rules give a discount on {a.Service}. Use an invoice or single entries for this package.");
                    (r.AgentCommission, r.AgentFee) = (a.Commission ?? 0, a.AgentFee ?? 0);
                }
                await rules.ApplyAsync(r, r.Application, pkg != null ? null : q.ServiceCharge, pkg != null ? 0 : q.CusDiscount, q.OverrideReason, pkg != null ? r.Application + ": " : "");
            }
        });
    }

    // ---------- helpers ----------
    /// <summary>One change of this document at a time; the row is read again after the lock.</summary>
    public Task LockAsync(Guid id) => db.Database.ExecuteSqlAsync($"SELECT 1 FROM invoices WHERE id = {id} FOR UPDATE");

    /// <summary>The customer's details at issue. A later change of the customer does not rewrite the document (GAP-068).</summary>
    private async Task BillToAsync(Invoice inv)
    {
        var c = inv.CustomerId is { } id ? await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id) : null;
        (inv.BillToName, inv.BillToTrn, inv.BillToAddress) = (c?.Name ?? "", c?.VatTrn ?? "", c?.Address ?? "");
    }

    /// <summary>An issued invoice that goes back to a customer it had before gets the details of that time, not those of today (GAP-068).</summary>
    private async Task BillToAgainAsync(Invoice inv)
    {
        foreach (var text in await db.InvoiceVersions.AsNoTracking().Where(v => v.InvoiceId == inv.Id).OrderByDescending(v => v.Revision).Select(v => v.Snapshot).ToListAsync())
        {
            var was = JsonSerializer.Deserialize<BillTo>(text, Json)!;
            if (was.CustomerId != inv.CustomerId || string.IsNullOrEmpty(was.BillToName)) continue;
            (inv.BillToName, inv.BillToTrn, inv.BillToAddress) = (was.BillToName, was.BillToTrn ?? "", was.BillToAddress ?? "");
            return;
        }
        await BillToAsync(inv);
    }

    private sealed record BillTo(Guid? CustomerId, string? BillToName, string? BillToTrn, string? BillToAddress);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The document as it is now, before the edit replaces it.</summary>
    private async Task KeepVersionAsync(Invoice inv, string? reason)
    {
        var name = await db.Users.AsNoTracking().Where(u => u.Id == tenant.UserId).Select(u => u.Name).FirstOrDefaultAsync() ?? "";
        db.InvoiceVersions.Add(new InvoiceVersion
        {
            InvoiceId = inv.Id, Revision = inv.Revision, SavedBy = tenant.UserId, SavedByName = name, Reason = reason?.Trim() is { Length: > 0 } r ? r[..Math.Min(r.Length, 300)] : "",
            Snapshot = JsonSerializer.Serialize(new
            {
                inv.Id, inv.Kind, inv.No, inv.Status, inv.Date, inv.CustomerId, inv.WalkIn, inv.StaffId, inv.VatApplicable, inv.VatInclusive, inv.VatRate, inv.Note, inv.DueDate, inv.ServiceSubtotal, inv.GovSubtotal,
                inv.DiscountTotal, inv.Vat, inv.Total, inv.SettingsVersion, inv.BillToName, inv.BillToTrn, inv.BillToAddress, inv.Revision,
                lines = inv.Lines.OrderBy(l => l.Position).Select(l => new { l.Id, l.Position, l.Description, l.ApplicationNo, l.Qty, l.GovFee, l.ServiceFee, l.Discount, l.Vat, l.ExpiryDate, l.DueDate, l.BeneficiaryId }),
            }, Json),
        });
    }

    private async Task RequireEmployeesAsync(Invoice inv)
    {
        foreach (var e in inv.Lines.Select(l => l.BeneficiaryId).OfType<Guid>().Distinct()) await PeopleRules.RequireEmployeeAsync(db, e, inv.CustomerId);
    }

    /// <summary>Changing an invoice changes its entries, so an approved entry protects the whole invoice (GAP-012).</summary>
    private async Task RequireMayChangeEntriesAsync(Guid invoiceId, TenantSettings settings)
    {
        foreach (var r in await db.Records.Where(r => r.InvoiceId == invoiceId).ToListAsync()) Db.RequireMayChange(r, settings, tenant);
    }

    private static List<InvoiceLine> BuildLines(InvoiceInput input, decimal rate)
    {
        var incl = input.VatInclusive && input.VatApplicable;
        var lines = input.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Description)).Select((l, i) => new InvoiceLine
        {
            Id = l.Id ?? Guid.NewGuid(), Position = i, Description = l.Description.Trim(), ApplicationNo = l.ApplicationNo?.Trim() ?? "",
            Qty = R2(l.Qty) > 0 ? R2(l.Qty) : 1, // the database keeps two decimals, so the total is made from the same quantity
            GovFee = R2(l.GovFee),
            ServiceFee = incl ? NetOfVat(l.ServiceFee, rate) : R2(l.ServiceFee),
            Discount = incl ? NetOfVat(l.Discount, rate) : R2(l.Discount),
            ExpiryDate = l.ExpiryDate, DueDate = l.DueDate, BeneficiaryId = l.BeneficiaryId,
        }).ToList();
        Db.Require(lines.Count > 0, "Add at least one line with a service.");
        Db.Require(lines.All(l => l.GovFee >= 0 && l.ServiceFee >= 0 && l.Discount >= 0), "Amounts can't be negative.");
        Db.Require(lines.All(l => l.Discount <= l.Qty * l.ServiceFee + 0.005m), "A discount can't be more than the service charge.");
        return lines;
    }

    /// <summary>VAT is charged on (service charge − discount) only; govt fees carry no VAT.</summary>
    public static void Totals(Invoice inv)
    {
        var rate = inv.VatApplicable ? inv.VatRate : 0;
        foreach (var l in inv.Lines) l.Vat = R2((l.Qty * l.ServiceFee - l.Discount) * rate / 100);
        inv.ServiceSubtotal = R2(inv.Lines.Sum(l => l.Qty * l.ServiceFee));
        inv.GovSubtotal = R2(inv.Lines.Sum(l => l.Qty * l.GovFee));
        inv.DiscountTotal = R2(inv.Lines.Sum(l => l.Discount));
        inv.Vat = R2(inv.Lines.Sum(l => l.Vat));
        inv.Total = R2(inv.ServiceSubtotal - inv.DiscountTotal + inv.Vat + inv.GovSubtotal);
    }

    private async Task<Dictionary<Guid, (Guid? Service, string Snapshot)>> CheckPricesAsync(Invoice inv, IEnumerable<InvoiceLine> lines, string? reason)
    {
        var used = new Dictionary<Guid, (Guid?, string)>();
        foreach (var l in lines.OrderBy(l => l.Position).ToList()) used[l.Id] = await rules.CheckLineAsync(inv, l, reason);
        return used;
    }

    /// <summary>Keeps one Record per invoice line. Agent, cash book, commission and work status stay as they were.</summary>
    private async Task<List<Record>> SyncRecordsAsync(Invoice inv, TenantSettings settings, Dictionary<Guid, (Guid? Service, string Snapshot)> prices)
    {
        var existing = await db.Records.Where(r => r.InvoiceId == inv.Id).ToListAsync();
        var result = new List<Record>();
        foreach (var l in inv.Lines.OrderBy(l => l.Position))
        {
            var r = existing.FirstOrDefault(x => x.InvoiceLineId == l.Id);
            if (r == null)
            {
                r = new Record { Kind = RecordKind.InvoiceLine, InvoiceId = inv.Id, InvoiceLineId = l.Id, Status = Db.NewStatus(settings), WorkStatus = WorkStatus.Pending };
                db.Records.Add(r);
            }
            r.TxnNo = inv.No; r.Date = inv.Date; r.CustomerId = inv.CustomerId; r.StaffId ??= inv.StaffId;
            r.Application = l.Description; r.ApplicationNo = l.ApplicationNo;
            r.Amount = R2(l.Qty * l.GovFee); r.ServiceCharge = R2(l.Qty * l.ServiceFee); r.CusDiscount = R2(l.Discount); r.VatAmount = l.Vat;
            r.DueDate = l.DueDate ?? inv.DueDate; r.ExpiryDate = l.ExpiryDate; r.BeneficiaryId = l.BeneficiaryId;
            if (prices.TryGetValue(l.Id, out var used)) (r.ServiceItemId, r.RuleSnapshot) = used;
            result.Add(r);
        }
        var lineIds = inv.Lines.Select(l => l.Id).ToHashSet();
        foreach (var r in existing.Where(r => r.InvoiceLineId is not { } lid || !lineIds.Contains(lid))) r.DeletedAt = DateTimeOffset.UtcNow;
        return result;
    }

    private async Task<Customer> WalkInCustomerAsync()
    {
        var c = await db.Customers.FirstOrDefaultAsync(x => x.Tier == "walking" && x.Name == "Walk-in Customer");
        if (c != null) return c;
        c = new Customer { Name = "Walk-in Customer", Tier = "walking" };
        db.Customers.Add(c);
        await db.SaveChangesAsync();
        return c;
    }
}
