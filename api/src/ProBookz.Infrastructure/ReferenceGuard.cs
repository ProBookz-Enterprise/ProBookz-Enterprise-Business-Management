using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;

namespace ProBookz.Infrastructure;

/// <summary>
/// Refuses to save an id that points to a record of another business (or to nothing). It runs inside SaveChanges, so every
/// entry route gets the same check. Each reference is compared with its own old value (same column, same kind of target): an
/// unchanged one of an old saved row is left alone, and an id that only stood in another column is checked like a new one.
/// It also refuses archived parties and staff who left for new work.
/// </summary>
public static class ReferenceGuard
{
    /// <param name="Column">The column the id came from; the compiler fills it in ("r.CustomerId").</param>
    private readonly record struct Ref(Type Target, Guid? Id, string Name, bool InUse = true, [CallerArgumentExpression(nameof(Id))] string Column = "");

    /// <summary>What a customer payment can be applied to: an invoice, or an entry without an invoice.</summary>
    private static readonly Type[] AllocationTargets = [typeof(Invoice), typeof(Record)];

    public static async Task CheckAsync(AppDbContext db, IEnumerable<EntityEntry<TenantEntity>> entries, CancellationToken ct)
    {
        var wanted = new Dictionary<Type, Dictionary<Guid, string>>();
        var inUse = new Dictionary<Type, HashSet<Guid>>();
        var targets = new HashSet<Guid>();
        foreach (var e in entries.Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            if (e.Entity is PaymentAllocation a && !(e.State == EntityState.Modified && OldValueIsKnown(e, nameof(a.TargetId)) && e.OriginalValues.GetValue<Guid>(nameof(a.TargetId)) == a.TargetId))
                targets.Add(a.TargetId);
            var before = e.State == EntityState.Modified ? OldReferences(e) : [];
            foreach (var r in Of(e.Entity))
                if (r.Id is { } id && !before.Contains((r.Column, r.Target, id)))
                {
                    (wanted.TryGetValue(r.Target, out var ids) ? ids : wanted[r.Target] = []).TryAdd(id, r.Name);
                    if (r.InUse) (inUse.TryGetValue(r.Target, out var u) ? u : inUse[r.Target] = []).Add(id);
                }
        }

        foreach (var (type, ids) in wanted)
        {
            // records of this kind and this business that are created in this same save are fine
            foreach (var id in NewIds(db, type)) ids.Remove(id);
            if (ids.Count == 0) continue;
            var found = await ExistingAsync(db, type, ids.Keys.ToList(), ct);
            foreach (var (id, name) in ids)
                if (!found.Contains(id)) throw new BusinessRuleException($"The selected {name} was not found.");
        }

        foreach (var (type, ids) in inUse)
            if (await NotInUseAsync(db, type, ids, ct) is { } gone)
                throw new BusinessRuleException(type == typeof(Staff) ? $"{gone} has left. Choose another staff member." : $"{gone} is archived. Restore it or choose another {wanted[type].Values.First()}.");

        foreach (var type in AllocationTargets)
        {
            targets.ExceptWith(NewIds(db, type));
            if (targets.Count > 0) targets.ExceptWith(await ExistingAsync(db, type, targets.ToList(), ct));
        }
        if (targets.Count > 0) throw new BusinessRuleException("The selected bill was not found.");
    }

    private static List<Guid> NewIds(AppDbContext db, Type type) =>
        db.ChangeTracker.Entries<TenantEntity>().Where(x => x.State == EntityState.Added && x.Entity.GetType() == type && x.Entity.TenantId == db.TenantId).Select(x => x.Entity.Id).ToList();

    /// <summary>The references the row had when it was read, each with its column and kind of target.</summary>
    private static HashSet<(string Column, Type Target, Guid Id)> OldReferences(EntityEntry e) =>
        Of((TenantEntity)e.OriginalValues.ToObject()).Where(r => r.Id != null && OldValueIsKnown(e, r.Column[(r.Column.LastIndexOf('.') + 1)..]))
            .Select(r => (r.Column, r.Target, r.Id!.Value)).ToHashSet();

    /// <summary>
    /// False when the whole row was marked as changed without reading it first (DbContext.Update). Then the "old" value is only a copy
    /// of the new one and proves nothing.
    /// </summary>
    private static bool OldValueIsKnown(EntityEntry e, string column)
    {
        var p = e.Property(column);
        return !p.IsModified || !p.Metadata.GetValueComparer().Equals(p.OriginalValue, p.CurrentValue);
    }

    private static Task<HashSet<Guid>> ExistingAsync(AppDbContext db, Type type, List<Guid> ids, CancellationToken ct) =>
        (Task<HashSet<Guid>>)typeof(ReferenceGuard).GetMethod(nameof(ExistingOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(type).Invoke(null, [db, ids, ct])!;

    private static async Task<HashSet<Guid>> ExistingOf<T>(AppDbContext db, List<Guid> ids, CancellationToken ct) where T : TenantEntity =>
        // soft-deleted rows still count: a payment can stay linked to a row that was deleted later
        (await db.Set<T>().IgnoreQueryFilters().Where(x => x.TenantId == db.TenantId && ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct)).ToHashSet();

    /// <summary>The name of the first archived party (or staff member who left) among these ids.</summary>
    private static async Task<string?> NotInUseAsync(AppDbContext db, Type type, HashSet<Guid> ids, CancellationToken ct) => type.Name switch
    {
        nameof(Staff) => await db.Staff.Where(x => ids.Contains(x.Id) && x.Status == "left").Select(x => x.Name).FirstOrDefaultAsync(ct),
        nameof(Domain.Entities.Customer) => await db.Customers.Where(x => ids.Contains(x.Id) && x.ArchivedAt != null).Select(x => x.Name).FirstOrDefaultAsync(ct),
        nameof(Domain.Entities.Agent) => await db.Agents.Where(x => ids.Contains(x.Id) && x.ArchivedAt != null).Select(x => x.Name).FirstOrDefaultAsync(ct),
        nameof(CashBook) => await db.CashBooks.Where(x => ids.Contains(x.Id) && x.ArchivedAt != null).Select(x => x.Name).FirstOrDefaultAsync(ct),
        nameof(Owner) => await db.Owners.Where(x => ids.Contains(x.Id) && x.ArchivedAt != null).Select(x => x.Name).FirstOrDefaultAsync(ct),
        nameof(Company) => await db.Companies.Where(x => ids.Contains(x.Id) && x.ArchivedAt != null).Select(x => x.Name).FirstOrDefaultAsync(ct),
        nameof(CompanyEmployee) => await db.CompanyEmployees.Where(x => ids.Contains(x.Id) && x.ArchivedAt != null).Select(x => x.Name).FirstOrDefaultAsync(ct),
        nameof(Representative) => await db.Representatives.Where(x => ids.Contains(x.Id) && x.ArchivedAt != null).Select(x => x.Name).FirstOrDefaultAsync(ct),
        nameof(ServiceItem) => await db.ServiceItems.Where(x => ids.Contains(x.Id) && x.ArchivedAt != null).Select(x => x.Name).FirstOrDefaultAsync(ct),
        _ => null,
    };

    private static Ref Party(string type, Guid? id, [CallerArgumentExpression(nameof(id))] string column = "") => type switch
    {
        PartyType.Customer => new(typeof(Customer), id, "customer", Column: column),
        PartyType.Agent => new(typeof(Agent), id, "agent", Column: column),
        PartyType.CashBook => new(typeof(CashBook), id, "cash book", Column: column),
        PartyType.Staff => new(typeof(Staff), id, "staff member", false, column),
        PartyType.Owner => new(typeof(Owner), id, "partner", Column: column),
        _ => throw new BusinessRuleException("Unknown party type."),
    };

    /// <summary>Old debts can still be settled with an archived customer, agent or partner; an archived cash book takes no more money.</summary>
    private static Ref Settle(string type, Guid? id, [CallerArgumentExpression(nameof(id))] string column = "") => Party(type, id, column) with { InUse = type == PartyType.CashBook };
    private static Ref Customer(Guid? id, [CallerArgumentExpression(nameof(id))] string column = "") => Party(PartyType.Customer, id, column);
    private static Ref Agent(Guid? id, [CallerArgumentExpression(nameof(id))] string column = "") => Party(PartyType.Agent, id, column);
    private static Ref Book(Guid? id, [CallerArgumentExpression(nameof(id))] string column = "") => Party(PartyType.CashBook, id, column);
    private static Ref Person(Guid? id, [CallerArgumentExpression(nameof(id))] string column = "") => Party(PartyType.Staff, id, column);
    private static Ref Worker(Guid? id, [CallerArgumentExpression(nameof(id))] string column = "") => Person(id, column) with { InUse = true };

    /// <summary>For the test that finds a reference column missing below.</summary>
    internal static IEnumerable<(string Column, Guid? Id)> References(TenantEntity e) => Of(e).Select(r => (r.Column, r.Id));

    /// <summary>Every reference a user can send, per table. A new table with references must be added here (see ReferenceGuardTests).</summary>
    private static IEnumerable<Ref> Of(TenantEntity entity) => entity switch
    {
        Record r => [Customer(r.CustomerId), Worker(r.StaffId), Book(r.CashBookId), Agent(r.AgentId), new(typeof(Invoice), r.InvoiceId, "invoice"),
            new(typeof(ServiceItem), r.ServiceItemId, "service"), new(typeof(CompanyEmployee), r.BeneficiaryId, "employee"), new(typeof(Representative), r.RepresentativeId, "PRO"),
            new(typeof(InvoiceLine), r.InvoiceLineId, "invoice line"), new(typeof(EntryBatch), r.BatchId, "bulk entry")],
        Invoice i => [Customer(i.CustomerId), Worker(i.StaffId), new(typeof(Enquiry), i.EnquiryId, "enquiry"), new(typeof(Invoice), i.FromQuoteId, "quotation"), new(typeof(Invoice), i.QuoteClaimId, "quotation"), new(typeof(Invoice), i.ConvertedToId, "invoice")],
        InvoiceLine l => [new(typeof(Invoice), l.InvoiceId, "invoice"), new(typeof(CompanyEmployee), l.BeneficiaryId, "employee")],
        InvoiceVersion v => [new(typeof(Invoice), v.InvoiceId, "invoice")],
        PaymentAllocation a => [new(typeof(Payment), a.PaymentId, "payment")],
        Payment p => [Settle(p.FromType, p.FromId), Settle(p.ToType, p.ToId)],
        Expense e => [Settle(e.PaidFromType, e.PaidFromId), Settle(PartyType.Owner, e.OwnerId), Person(e.HrStaffId), Book(e.LoanId),
            new(typeof(PayrollLine), e.PayrollLineId, "payroll line"), new(typeof(ReferralGroup), e.CommissionGroupId, "commission group"), new(typeof(Bill), e.BillId, "bill")],
        Adjustment a => [Settle(a.AccountType, a.AccountId), new(typeof(Reconciliation), a.ReconciliationId, "reconciliation")],
        Reconciliation r => [Settle(r.AccountType, r.AccountId)],
        CardStatement s => [Book(s.CashBookId)],
        LoanDetail d => [Book(d.CashBookId), Book(d.PayFromCashBookId)],
        BankLine b => [Book(b.CashBookId), new(b.MatchType switch { "payment" => typeof(Payment), "expense" => typeof(Expense), _ => typeof(Record) }, b.MatchId, "matching entry")],
        ReferralGroup g => g.CustomerIds.Select(id => Customer(id, nameof(g.CustomerIds))).Append(new(typeof(Representative), g.RepresentativeId, "PRO")),
        Domain.Entities.Customer c => [new(typeof(CustomerGroup), c.GroupId, "customer group")],
        Representative r => r.CustomerIds.Select(id => Customer(id, nameof(r.CustomerIds))).Concat(r.CompanyIds.Select(id => new Ref(typeof(Company), id, "company", Column: nameof(r.CompanyIds)))),
        ServiceRule r => [new(typeof(ServiceItem), r.ServiceItemId, "service"), new(typeof(ServiceItem), r.TargetServiceId, "service"), Agent(r.AgentId), Customer(r.CustomerId),
            new(typeof(CustomerGroup), r.GroupId, "customer group")],
        Department d => [Person(d.HeadStaffId)],
        Staff s => [new(typeof(Department), s.DepartmentId, "department")],
        Company c => [Customer(c.CustomerId)],
        CompanyEmployee e => [new(typeof(Company), e.CompanyId, "company")],
        EntityDocument d => [new(d.OwnerType == "employee" ? typeof(CompanyEmployee) : typeof(Company), d.OwnerId, d.OwnerType == "employee" ? "employee" : "company"), new(typeof(StoredFile), d.FileId, "file")],
        Renewal r => [new(typeof(OfficeDocument), r.DocumentId, "document"), new(typeof(Expense), r.ExpenseId, "expense")],
        Bill b => [Book(b.CashBookId)],
        ChequeIn c => [Customer(c.CustomerId), Book(c.DepositCashBookId), new(typeof(Payment), c.PaymentId, "payment")],
        ChequeOut c => [Book(c.CashBookId), new(typeof(Expense), c.ExpenseId, "expense"), new(typeof(Payment), c.PaymentId, "payment"), new(typeof(Rent), c.RentId, "rent contract")],
        StaffReminder r => r.StaffIds.Select(id => Person(id, nameof(r.StaffIds))).Concat(r.DoneStaffIds.Select(id => Person(id, nameof(r.DoneStaffIds)))),
        Leave l => [Person(l.StaffId)],
        Attendance a => [Person(a.StaffId)],
        PayrollLine l => [new(typeof(PayrollRun), l.RunId, "payroll"), Person(l.StaffId)],
        _ => [],
    };
}
