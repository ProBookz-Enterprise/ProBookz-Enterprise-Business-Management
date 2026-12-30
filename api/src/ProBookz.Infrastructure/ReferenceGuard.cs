using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;

namespace ProBookz.Infrastructure;

/// <summary>
/// Refuses to save an id that points to a record of another business (or to nothing). It runs inside SaveChanges, so every
/// entry route gets the same check. Only new or changed references are checked: an old saved row can still be edited.
/// </summary>
public static class ReferenceGuard
{
    private readonly record struct Ref(Type Target, Guid? Id, string Name);

    /// <summary>What a customer payment can be applied to: an invoice, or an entry without an invoice.</summary>
    private static readonly Type[] AllocationTargets = [typeof(Invoice), typeof(Record)];

    public static async Task CheckAsync(AppDbContext db, IEnumerable<EntityEntry<TenantEntity>> entries, CancellationToken ct)
    {
        var wanted = new Dictionary<Type, Dictionary<Guid, string>>();
        var targets = new HashSet<Guid>();
        foreach (var e in entries.Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            var before = e.State == EntityState.Modified ? OriginalIds(e) : [];
            if (e.Entity is PaymentAllocation a && !before.Contains(a.TargetId)) targets.Add(a.TargetId);
            foreach (var r in Of(e.Entity))
                if (r.Id is { } id && !before.Contains(id))
                    (wanted.TryGetValue(r.Target, out var ids) ? ids : wanted[r.Target] = []).TryAdd(id, r.Name);
        }

        foreach (var (type, ids) in wanted)
        {
            // records created in this same save are fine
            foreach (var id in NewIds(db, type)) ids.Remove(id);
            if (ids.Count == 0) continue;
            var found = await ExistingAsync(db, type, ids.Keys.ToList(), ct);
            foreach (var (id, name) in ids)
                if (!found.Contains(id)) throw new BusinessRuleException($"The selected {name} was not found.");
        }

        foreach (var type in AllocationTargets)
        {
            targets.ExceptWith(NewIds(db, type));
            if (targets.Count > 0) targets.ExceptWith(await ExistingAsync(db, type, targets.ToList(), ct));
        }
        if (targets.Count > 0) throw new BusinessRuleException("The selected bill was not found.");
    }

    private static List<Guid> NewIds(AppDbContext db, Type type) =>
        db.ChangeTracker.Entries<TenantEntity>().Where(x => x.State == EntityState.Added && x.Entity.GetType() == type).Select(x => x.Entity.Id).ToList();

    private static HashSet<Guid> OriginalIds(EntityEntry e)
    {
        var set = new HashSet<Guid>();
        foreach (var p in e.Properties)
            if (p.OriginalValue is Guid g) set.Add(g);
            else if (p.OriginalValue is IEnumerable<Guid> many) set.UnionWith(many);
        return set;
    }

    private static Task<HashSet<Guid>> ExistingAsync(AppDbContext db, Type type, List<Guid> ids, CancellationToken ct) =>
        (Task<HashSet<Guid>>)typeof(ReferenceGuard).GetMethod(nameof(ExistingOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(type).Invoke(null, [db, ids, ct])!;

    private static async Task<HashSet<Guid>> ExistingOf<T>(AppDbContext db, List<Guid> ids, CancellationToken ct) where T : TenantEntity =>
        // soft-deleted rows still count: a payment can stay linked to a row that was deleted later
        (await db.Set<T>().IgnoreQueryFilters().Where(x => x.TenantId == db.TenantId && ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct)).ToHashSet();

    private static Ref Party(string type, Guid? id) => type switch
    {
        PartyType.Customer => new(typeof(Customer), id, "customer"),
        PartyType.Agent => new(typeof(Agent), id, "agent"),
        PartyType.CashBook => new(typeof(CashBook), id, "cash book"),
        PartyType.Staff => new(typeof(Staff), id, "staff member"),
        PartyType.Owner => new(typeof(Owner), id, "partner"),
        _ => throw new BusinessRuleException("Unknown party type."),
    };

    private static Ref Customer(Guid? id) => Party(PartyType.Customer, id);
    private static Ref Agent(Guid? id) => Party(PartyType.Agent, id);
    private static Ref Book(Guid? id) => Party(PartyType.CashBook, id);
    private static Ref Person(Guid? id) => Party(PartyType.Staff, id);

    /// <summary>For the test that finds a reference column missing below.</summary>
    internal static IEnumerable<(Type Target, Guid? Id)> References(TenantEntity e) => Of(e).Select(r => (r.Target, r.Id));

    /// <summary>Every reference a user can send, per table. A new table with references must be added here (see ReferenceGuardTests).</summary>
    private static IEnumerable<Ref> Of(TenantEntity entity) => entity switch
    {
        Record r => [Customer(r.CustomerId), Person(r.StaffId), Book(r.CashBookId), Agent(r.AgentId), new(typeof(Invoice), r.InvoiceId, "invoice")],
        Invoice i => [Customer(i.CustomerId), Person(i.StaffId), new(typeof(Enquiry), i.EnquiryId, "enquiry")],
        Payment p => [Party(p.FromType, p.FromId), Party(p.ToType, p.ToId)],
        Expense e => [Party(e.PaidFromType, e.PaidFromId), Party(PartyType.Owner, e.OwnerId), Person(e.HrStaffId), Book(e.LoanId),
            new(typeof(PayrollLine), e.PayrollLineId, "payroll line"), new(typeof(ReferralGroup), e.CommissionGroupId, "commission group"), new(typeof(Bill), e.BillId, "bill")],
        Adjustment a => [Party(a.AccountType, a.AccountId), new(typeof(Reconciliation), a.ReconciliationId, "reconciliation")],
        Reconciliation r => [Party(r.AccountType, r.AccountId)],
        CardStatement s => [Book(s.CashBookId)],
        LoanDetail d => [Book(d.CashBookId), Book(d.PayFromCashBookId)],
        BankLine b => [Book(b.CashBookId), new(b.MatchType switch { "payment" => typeof(Payment), "expense" => typeof(Expense), _ => typeof(Record) }, b.MatchId, "matching entry")],
        ReferralGroup g => g.CustomerIds.Select(id => Customer(id)),
        Department d => [Person(d.HeadStaffId)],
        Staff s => [new(typeof(Department), s.DepartmentId, "department")],
        Company c => [Customer(c.CustomerId)],
        CompanyEmployee e => [new(typeof(Company), e.CompanyId, "company")],
        EntityDocument d => [new(d.OwnerType == "employee" ? typeof(CompanyEmployee) : typeof(Company), d.OwnerId, d.OwnerType == "employee" ? "employee" : "company"), new(typeof(StoredFile), d.FileId, "file")],
        Renewal r => [new(typeof(OfficeDocument), r.DocumentId, "document"), new(typeof(Expense), r.ExpenseId, "expense")],
        Bill b => [Book(b.CashBookId)],
        ChequeIn c => [Customer(c.CustomerId), Book(c.DepositCashBookId), new(typeof(Payment), c.PaymentId, "payment")],
        ChequeOut c => [Book(c.CashBookId), new(typeof(Expense), c.ExpenseId, "expense"), new(typeof(Payment), c.PaymentId, "payment"), new(typeof(Rent), c.RentId, "rent contract")],
        StaffReminder r => r.StaffIds.Concat(r.DoneStaffIds).Select(id => Person(id)),
        Leave l => [Person(l.StaffId)],
        Attendance a => [Person(a.StaffId)],
        PayrollLine l => [new(typeof(PayrollRun), l.RunId, "payroll"), Person(l.StaffId)],
        _ => [],
    };
}
