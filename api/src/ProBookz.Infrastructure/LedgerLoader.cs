using Microsoft.EntityFrameworkCore;
using ProBookz.Application.Ledger;
using ProBookz.Domain.Entities;

namespace ProBookz.Infrastructure;

/// <summary>Loads one tenant's data into a <see cref="LedgerSnapshot"/> (read-only, no tracking).</summary>
public sealed class LedgerLoader(AppDbContext db)
{
    public async Task<Ledger> LoadAsync(DateOnly? today = null, CancellationToken ct = default)
    {
        var snap = new LedgerSnapshot
        {
            Settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.TenantId == db.TenantId, ct) ?? new TenantSettings { TenantId = db.TenantId },
            CashBooks = await db.CashBooks.AsNoTracking().ToListAsync(ct),
            Customers = await db.Customers.AsNoTracking().ToListAsync(ct),
            Agents = await db.Agents.AsNoTracking().ToListAsync(ct),
            Staff = await db.Staff.AsNoTracking().ToListAsync(ct),
            Owners = await db.Owners.AsNoTracking().ToListAsync(ct),
            Records = await db.Records.AsNoTracking().ToListAsync(ct),
            Invoices = await db.Invoices.AsNoTracking().ToListAsync(ct),
            InvoiceLines = await db.InvoiceLines.AsNoTracking().ToListAsync(ct),
            Payments = await db.Payments.AsNoTracking().Include(p => p.Allocations).ToListAsync(ct),
            Expenses = await db.Expenses.AsNoTracking().ToListAsync(ct),
            Adjustments = await db.Adjustments.AsNoTracking().ToListAsync(ct),
            ReferralGroups = await db.ReferralGroups.AsNoTracking().ToListAsync(ct),
            Leave = await db.Leave.AsNoTracking().ToListAsync(ct),
            CardStatements = await db.CardStatements.AsNoTracking().ToListAsync(ct),
            LoanDetails = await db.LoanDetails.AsNoTracking().ToListAsync(ct),
            ChequesIn = await db.ChequesIn.AsNoTracking().ToListAsync(ct),
            ChequesOut = await db.ChequesOut.AsNoTracking().ToListAsync(ct),
            OfficeDocuments = await db.OfficeDocuments.AsNoTracking().ToListAsync(ct),
            Rents = await db.Rents.AsNoTracking().ToListAsync(ct),
            Bills = await db.Bills.AsNoTracking().ToListAsync(ct),
            VatReturns = await db.VatReturns.AsNoTracking().ToListAsync(ct),
            Reminders = await db.Reminders.AsNoTracking().ToListAsync(ct),
            Enquiries = await db.Enquiries.AsNoTracking().ToListAsync(ct),
            Companies = await db.Companies.AsNoTracking().ToListAsync(ct),
            CompanyEmployees = await db.CompanyEmployees.AsNoTracking().ToListAsync(ct),
            EntityDocuments = await db.EntityDocuments.AsNoTracking().ToListAsync(ct),
        };
        return new Ledger(snap, today ?? DateOnly.FromDateTime(DubaiNow()));
    }

    /// <summary>Business dates follow UAE time.</summary>
    public static DateTime DubaiNow() => DateTime.UtcNow.AddHours(4);
}
