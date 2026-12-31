using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;

namespace ProBookz.Infrastructure;

public class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant) : DbContext(options)
{
    /// <summary>Used by the global query filters; every query is limited to this tenant.</summary>
    public Guid TenantId => _actingTenant ?? tenant.TenantId;
    /// <summary>True only for the super admin's business list, which counts entries per business (PostgreSQL policy platform_read).</summary>
    public bool PlatformRead { get; private set; }
    private Guid? _actingTenant;
    public ITenantContext Tenant => tenant;

    /// <summary>
    /// Works in another business for the rest of this request: sign-up (the business is new), joining by invitation, and
    /// super admin changes that must be written to that business's audit log.
    /// </summary>
    public async Task ActAsTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        _actingTenant = tenantId;
        await RefreshSessionAsync(ct);
    }

    /// <summary>Call only after the super admin check. Opens read access to entry counts of all businesses, nothing else.</summary>
    public async Task AllowPlatformReadAsync(CancellationToken ct = default)
    {
        PlatformRead = true;
        await RefreshSessionAsync(ct);
    }

    private async Task RefreshSessionAsync(CancellationToken ct)
    {
        var conn = Database.GetDbConnection();
        if (conn.State == System.Data.ConnectionState.Open) await TenantSessionInterceptor.ApplyAsync(conn, this, ct);
    }

    protected override void OnConfiguring(DbContextOptionsBuilder b) => b.AddInterceptors(TenantSessionInterceptor.Instance);

    // platform (not tenant-filtered)
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordReset> PasswordResets => Set<PasswordReset>();
    public DbSet<NumberSeries> NumberSeries => Set<NumberSeries>();
    public DbSet<TenantSettings> Settings => Set<TenantSettings>();

    // tenant data
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Staff> Staff => Set<Staff>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CashBook> CashBooks => Set<CashBook>();
    public DbSet<Owner> Owners => Set<Owner>();
    public DbSet<Package> Packages => Set<Package>();
    public DbSet<CustomerGroup> CustomerGroups => Set<CustomerGroup>();
    public DbSet<Representative> Representatives => Set<Representative>();
    public DbSet<ServiceItem> ServiceItems => Set<ServiceItem>();
    public DbSet<ServiceRule> ServiceRules => Set<ServiceRule>();
    public DbSet<OpeningBatch> OpeningBatches => Set<OpeningBatch>();
    public DbSet<SettingsRevision> SettingsRevisions => Set<SettingsRevision>();
    public DbSet<Record> Records => Set<Record>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<InvoiceVersion> InvoiceVersions => Set<InvoiceVersion>();
    public DbSet<EntryBatch> EntryBatches => Set<EntryBatch>();
    public DbSet<Enquiry> Enquiries => Set<Enquiry>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<Adjustment> Adjustments => Set<Adjustment>();
    public DbSet<Reconciliation> Reconciliations => Set<Reconciliation>();
    public DbSet<CardStatement> CardStatements => Set<CardStatement>();
    public DbSet<LoanDetail> LoanDetails => Set<LoanDetail>();
    public DbSet<BankLine> BankLines => Set<BankLine>();
    public DbSet<VatReturn> VatReturns => Set<VatReturn>();
    public DbSet<ReferralGroup> ReferralGroups => Set<ReferralGroup>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<CompanyEmployee> CompanyEmployees => Set<CompanyEmployee>();
    public DbSet<EntityDocument> EntityDocuments => Set<EntityDocument>();
    public DbSet<TrackedDocument> TrackedDocuments => Set<TrackedDocument>();
    public DbSet<OfficeDocument> OfficeDocuments => Set<OfficeDocument>();
    public DbSet<Renewal> Renewals => Set<Renewal>();
    public DbSet<Rent> Rents => Set<Rent>();
    public DbSet<Bill> Bills => Set<Bill>();
    public DbSet<ChequeIn> ChequesIn => Set<ChequeIn>();
    public DbSet<ChequeOut> ChequesOut => Set<ChequeOut>();
    public DbSet<Reminder> Reminders => Set<Reminder>();
    public DbSet<StaffReminder> StaffReminders => Set<StaffReminder>();
    public DbSet<HubService> HubServices => Set<HubService>();
    public DbSet<HubContact> HubContacts => Set<HubContact>();
    public DbSet<Leave> Leave => Set<Leave>();
    public DbSet<Attendance> Attendance => Set<Attendance>();
    public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();
    public DbSet<PayrollLine> PayrollLines => Set<PayrollLine>();
    public DbSet<StoredFile> Files => Set<StoredFile>();
    public DbSet<SavedRequest> SavedRequests => Set<SavedRequest>();

    /// <summary>Starts a transaction, or joins the one that is already open (SaveOnceFilter wraps the whole request in one).</summary>
    public async Task<Unit> BeginAsync() => new(Database.CurrentTransaction == null ? await Database.BeginTransactionAsync() : null);

    public sealed class Unit(IDbContextTransaction? own) : IAsyncDisposable
    {
        public Task CommitAsync() => own?.CommitAsync() ?? Task.CompletedTask;
        public ValueTask DisposeAsync() => own?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<decimal>().HavePrecision(14, 2);
        b.Properties<decimal?>().HavePrecision(14, 2);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>().HasIndex(u => u.Email).IsUnique();
        b.Entity<Membership>().HasIndex(m => new { m.UserId, m.TenantId }).IsUnique();
        b.Entity<Invitation>().HasIndex(i => i.TokenHash).IsUnique();
        b.Entity<RefreshToken>().HasIndex(r => r.TokenHash).IsUnique();
        b.Entity<PasswordReset>().HasIndex(r => r.TokenHash).IsUnique();
        b.Entity<StoredFile>().HasIndex(f => new { f.TenantId, f.OwnerType, f.OwnerId });
        b.Entity<NumberSeries>().HasKey(x => new { x.TenantId, x.Series });

        var dictConverter = new ValueConverter<Dictionary<string, string>, string>(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<Dictionary<string, string>>(v, (JsonSerializerOptions?)null) ?? new Dictionary<string, string>());
        var dictComparer = new ValueComparer<Dictionary<string, string>>(
            (a, c) => JsonSerializer.Serialize(a, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(c, (JsonSerializerOptions?)null),
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null).GetHashCode(),
            v => new Dictionary<string, string>(v));
        b.Entity<TenantSettings>(e =>
        {
            e.HasKey(x => x.TenantId);
            e.Property(x => x.Prefixes).HasConversion(dictConverter, dictComparer).HasColumnType("jsonb");
        });

        b.Entity<Package>().OwnsMany(p => p.Steps, o => o.ToJson());
        b.Entity<TrackedDocument>().OwnsMany(x => x.Moves, o => o.ToJson());
        b.Entity<StaffReminder>().OwnsMany(x => x.Replies, o => o.ToJson());
        b.Entity<AuditLog>().Property(x => x.Changes).HasColumnType("jsonb");
        b.Entity<SettingsRevision>().Property(x => x.Changes).HasColumnType("jsonb");
        b.Entity<SettingsRevision>().HasIndex(x => new { x.TenantId, x.Version }).IsUnique().HasFilter("version > 0");
        b.Entity<OpeningBatch>().OwnsMany(x => x.Rows, o => o.ToJson());
        b.Entity<OpeningBatch>().HasIndex(x => new { x.TenantId, x.Hash }).IsUnique();
        // two approved rules for the same case from the same day would be a conflict
        b.Entity<ServiceRule>().HasIndex(x => new { x.TenantId, x.Kind, x.ServiceItemId, x.AgentId, x.CustomerId, x.GroupId, x.FromAmount, x.EffectiveFrom })
            .IsUnique().AreNullsDistinct(false).HasFilter("status = 'approved'").HasDatabaseName("ix_service_rules_one_approved");

        b.Entity<Invoice>().HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Payment>().HasMany(p => p.Allocations).WithOne().HasForeignKey(a => a.PaymentId).OnDelete(DeleteBehavior.Cascade);

        b.Entity<Invoice>().HasIndex(i => new { i.TenantId, i.QuoteClaimId }).IsUnique().HasFilter("quote_claim_id IS NOT NULL").HasDatabaseName("ix_invoices_one_per_quotation");
        b.Entity<TenantSettings>().Property(x => x.CreditWarnPercent).HasDefaultValue(100);
        b.Entity<InvoiceVersion>().Property(x => x.Snapshot).HasColumnType("jsonb");
        b.Entity<InvoiceVersion>().HasIndex(x => new { x.TenantId, x.InvoiceId, x.Revision }).IsUnique();
        b.Entity<EntryBatch>().OwnsMany(x => x.Rows, o => o.ToJson());
        b.Entity<EntryBatch>().HasIndex(x => new { x.TenantId, x.No }).IsUnique();
        b.Entity<Record>().HasIndex(r => new { r.TenantId, r.BatchId });
        b.Entity<AuditLog>().HasIndex(x => new { x.TenantId, x.EntityId });
        b.Entity<SavedRequest>().HasIndex(x => new { x.TenantId, x.Key }).IsUnique();
        b.Entity<SavedRequest>().HasIndex(x => new { x.TenantId, x.CreatedAt });
        foreach (var et in b.Model.GetEntityTypes().Where(t => typeof(IVersioned).IsAssignableFrom(t.ClrType)).ToList())
            b.Entity(et.ClrType).Property(nameof(IVersioned.RowVersion)).IsRowVersion();

        // useful indexes for the busy tables
        b.Entity<Record>().HasIndex(r => new { r.TenantId, r.Date });
        b.Entity<Record>().HasIndex(r => new { r.TenantId, r.CustomerId });
        b.Entity<Record>().HasIndex(r => new { r.TenantId, r.InvoiceId });
        b.Entity<Record>().HasIndex(r => new { r.TenantId, r.AgentId });
        b.Entity<Record>().HasIndex(r => new { r.TenantId, r.CashBookId });
        b.Entity<Invoice>().HasIndex(i => new { i.TenantId, i.No }).IsUnique();
        b.Entity<Payment>().HasIndex(p => new { p.TenantId, p.Date });
        b.Entity<Expense>().HasIndex(e => new { e.TenantId, e.Date });
        b.Entity<Attendance>().HasIndex(a => new { a.TenantId, a.StaffId, a.Date }).IsUnique();
        b.Entity<PayrollRun>().HasIndex(r => new { r.TenantId, r.Month }).IsUnique();
        b.Entity<PayrollLine>().HasIndex(l => new { l.TenantId, l.RunId, l.StaffId }).IsUnique();
        b.Entity<VatReturn>().HasIndex(v => new { v.TenantId, v.PeriodEnd }).IsUnique();

        // tenant isolation (+ soft delete) on every tenant entity
        var apply = typeof(AppDbContext).GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var et in b.Model.GetEntityTypes().Where(t => !t.IsOwned() && typeof(TenantEntity).IsAssignableFrom(t.ClrType)).ToList())
        {
            apply.MakeGenericMethod(et.ClrType).Invoke(this, [b]);
            b.Entity(et.ClrType).HasIndex(nameof(TenantEntity.TenantId));
        }
    }

    private void ApplyTenantFilter<T>(ModelBuilder b) where T : TenantEntity
    {
        if (typeof(ISoftDelete).IsAssignableFrom(typeof(T)))
            b.Entity<T>().HasQueryFilter(e => e.TenantId == TenantId && EF.Property<DateTimeOffset?>(e, nameof(ISoftDelete.DeletedAt)) == null);
        else
            b.Entity<T>().HasQueryFilter(e => e.TenantId == TenantId);
    }

    private static readonly HashSet<Type> Audited =
    [
        typeof(Record), typeof(Invoice), typeof(InvoiceLine), typeof(Payment), typeof(Expense), typeof(Adjustment),
        typeof(PayrollLine), typeof(PayrollRun), typeof(ChequeIn), typeof(ChequeOut), typeof(CashBook), typeof(Customer), typeof(Agent),
        typeof(Staff), typeof(Owner), typeof(Department), typeof(ReferralGroup), typeof(Company), typeof(CompanyEmployee), typeof(CustomerGroup), typeof(Representative),
        typeof(ServiceItem), typeof(ServiceRule),
    ];
    // StoredFile is audited by hand in FileEndpoints (logging the bytes would bloat the audit log).
    // Users, memberships, invitations, plans, settings, packages (with their steps) and opening balance batches are audited by hand with AddAudit.

    /// <summary>Adds an audit row for a change that is not a business record (roles, invitations, plan, password links).</summary>
    public void AddAudit(string action, string entityType, Guid entityId, object changes, Guid? userId = null) => AuditLogs.Add(new AuditLog
    {
        TenantId = TenantId, UserId = userId ?? tenant.UserId, Action = action, EntityType = entityType, EntityId = entityId, Changes = JsonSerializer.Serialize(changes),
    });

    /// <summary>Only the backup import turns this off: it gives every id a new value, so no id can point to another business; old amounts are taken over as they are.</summary>
    public bool CheckReferences { get; set; } = true;

    public override async Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        var audits = new List<AuditLog>();
        var entries = ChangeTracker.Entries<TenantEntity>().ToList();
        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added && entry.Entity.TenantId == Guid.Empty) entry.Entity.TenantId = TenantId;
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && (entry.Entity.TenantId != TenantId || TenantId == Guid.Empty
                || entry.State != EntityState.Added && entry.Property(x => x.TenantId).OriginalValue != TenantId)) // a row can't be moved here from another business
                throw new InvalidOperationException("Cross-tenant write blocked.");
        }
        // another agent means that agent's present settlement, not the one kept for the old agent
        foreach (var r in ChangeTracker.Entries<Record>().Where(e => e.State == EntityState.Modified && e.Property(x => x.AgentId).IsModified)) r.Property(x => x.AgentSettlement).CurrentValue = null;
        if (CheckReferences)
        {
            await ReferenceGuard.CheckAsync(this, entries, ct);
            await EntryGuard.CheckAsync(this, ct);
        }
        foreach (var entry in entries)
        {
            if (!Audited.Contains(entry.Entity.GetType()) || entry.State is EntityState.Unchanged or EntityState.Detached) continue;

            var changes = new Dictionary<string, object?>();
            foreach (var p in entry.Properties)
            {
                if (entry.State == EntityState.Modified && !p.IsModified || p.Metadata.Name == nameof(IVersioned.RowVersion)) continue;
                changes[p.Metadata.Name] = entry.State switch
                {
                    EntityState.Added => p.CurrentValue,
                    EntityState.Deleted => p.OriginalValue,
                    _ => new { from = p.OriginalValue, to = p.CurrentValue },
                };
            }
            var isSoftDelete = entry.Entity is ISoftDelete sd && entry.State == EntityState.Modified && sd.DeletedAt != null;
            audits.Add(new AuditLog
            {
                TenantId = entry.Entity.TenantId,
                UserId = tenant.UserId,
                Action = isSoftDelete ? "deleted" : entry.State.ToString().ToLowerInvariant(),
                EntityType = entry.Entity.GetType().Name,
                EntityId = entry.Entity.Id,
                Changes = JsonSerializer.Serialize(changes),
            });
        }
        if (audits.Count > 0) AuditLogs.AddRange(audits);
        return await base.SaveChangesAsync(ct);
    }
}
