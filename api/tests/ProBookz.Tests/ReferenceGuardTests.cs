using Microsoft.EntityFrameworkCore;
using ProBookz.Application;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using ProBookz.Domain;
using Record = ProBookz.Domain.Entities.Record;

namespace ProBookz.Tests;

/// <summary>Fails when somebody adds a column that points to another table but forgets the check that it belongs to the same business.</summary>
public class ReferenceGuardTests
{
    // set by the server from the signed-in user, or a link that has its own check
    private static readonly HashSet<string> NotFromTheUser =
    [
        "AuditLog.UserId", "AuditLog.EntityId", "Reminder.UserId", "StoredFile.OwnerId", "StoredFile.UploadedBy",
        "PaymentAllocation.TargetId", // checked against bills and entries (ReferenceGuard.AllocationTargets)
        "Adjustment.DecidedBy",
        "ServiceRule.DecidedBy", "OpeningBatch.SavedBy", "SettingsRevision.ProposedBy", "SettingsRevision.DecidedBy",
        "Record.ManagerApprovedBy", "Record.FinalApprovedBy", "Record.RejectedBy", "SavedRequest.UserId",
        "InvoiceVersion.SavedBy", "EntryBatch.SavedBy",
    ];

    public static TheoryData<string, string> Columns()
    {
        var data = new TheoryData<string, string>();
        foreach (var t in typeof(TenantEntity).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(TenantEntity)) && !t.IsAbstract))
            foreach (var p in t.GetProperties().Where(p => p.CanWrite && p.Name is not ("Id" or "TenantId")))
                if (p.PropertyType == typeof(Guid) || p.PropertyType == typeof(Guid?) || p.PropertyType == typeof(List<Guid>))
                    if (!NotFromTheUser.Contains($"{t.Name}.{p.Name}")) data.Add(t.Name, p.Name);
        return data;
    }

    [Theory, MemberData(nameof(Columns))]
    public void Every_reference_column_is_checked(string type, string column)
    {
        var t = typeof(TenantEntity).Assembly.GetTypes().Single(x => x.Name == type && x.IsSubclassOf(typeof(TenantEntity)));
        var e = (TenantEntity)Activator.CreateInstance(t)!;
        foreach (var p in t.GetProperties().Where(p => p.Name is "FromType" or "ToType" or "PaidFromType" or "AccountType")) p.SetValue(e, PartyType.Customer);
        var id = Guid.NewGuid();
        var col = t.GetProperty(column)!;
        col.SetValue(e, col.PropertyType == typeof(List<Guid>) ? new List<Guid> { id } : id);
        Assert.Contains(ReferenceGuard.References(e), r => r.Id == id && r.Column.Split('.')[^1] == column);
    }
}

/// <summary>P01 review, section 3: a reference is compared with the old value of its own column, never with another id of the same row.</summary>
[Collection("app")]
public class ReferenceChangeTests(AppFixture app)
{
    private static readonly DateOnly Day = new(2026, 12, 20);
    private AppDbContext Db(Client c) => AppFixture.Context(app.AppDb, c.TenantId);
    private static Record Entry(Guid customer) => new() { TxnNo = "T-" + Guid.NewGuid().ToString("N")[..8], Date = Day, CustomerId = customer, Application = "Synthetic service" };

    private static async Task Refused(AppDbContext db, string what) =>
        Assert.Contains(what, (await Assert.ThrowsAsync<BusinessRuleException>(() => db.SaveChangesAsync())).Message);

    /// <summary>Writes a wrong id past the application, as an old database could hold it.</summary>
    private Task Spoil(string table, string column, Guid value, Guid row) =>
        AppFixture.Sql(app.AdminDb, $"SET session_replication_role = replica; UPDATE {table} SET {column} = '{value}' WHERE id = '{row}'");

    [DbFact]
    public async Task An_id_cannot_move_to_another_column()
    {
        Client a = await app.Business("A"), b = await app.Business("B");
        Guid customer = await a.Create("/customers", new { name = "Customer" }), foreign = await b.Create("/customers", new { name = "Foreign" });
        Guid row;
        await using (var db = Db(a)) { var r = Entry(customer); db.Records.Add(r); await db.SaveChangesAsync(); row = r.Id; }

        // the customer id is already in the row; as agent, cash book, service or staff it is still wrong
        (string What, Action<Record> Move)[] moves =
        [
            ("agent", r => r.AgentId = customer), ("cash book", r => r.CashBookId = customer), ("service", r => r.ServiceItemId = customer),
            ("staff member", r => r.StaffId = customer), ("invoice", r => r.InvoiceId = customer), ("invoice line", r => r.InvoiceLineId = customer), ("PRO", r => r.RepresentativeId = customer),
        ];
        foreach (var (what, move) in moves)
        {
            await using var db = Db(a);
            move(await db.Records.SingleAsync(x => x.Id == row));
            await Refused(db, $"The selected {what} was not found.");
        }

        // a wrong id that an old row already holds in one column does not become valid in another one
        await Spoil("records", "agent_id", foreign, row);
        await using (var db = Db(a))
        {
            (await db.Records.SingleAsync(x => x.Id == row)).CustomerId = foreign;
            await Refused(db, "The selected customer was not found.");
        }

        // the same between two lists of one row
        Guid staff = await a.Create("/staff", new { name = "Staff" }), foreignStaff = await b.Create("/staff", new { name = "Foreign staff" }), reminder;
        await using (var db = Db(a)) { var r = new StaffReminder { Message = "x", StaffIds = [staff] }; db.StaffReminders.Add(r); await db.SaveChangesAsync(); reminder = r.Id; }
        await AppFixture.Sql(app.AdminDb, $"UPDATE staff_reminders SET staff_ids = ARRAY['{staff}', '{foreignStaff}']::uuid[] WHERE id = '{reminder}'");
        await using (var db = Db(a))
        {
            (await db.StaffReminders.SingleAsync(x => x.Id == reminder)).DoneStaffIds = [foreignStaff];
            await Refused(db, "The selected staff member was not found.");
        }
        await using (var db = Db(a))
        {
            (await db.StaffReminders.SingleAsync(x => x.Id == reminder)).DoneStaffIds = [staff];
            await db.SaveChangesAsync();
        }
    }

    [DbFact]
    public async Task The_kind_of_account_must_fit_the_id()
    {
        var a = await app.Business();
        Guid customer = await a.Create("/customers", new { name = "Customer" }), agent = await a.Create("/agents", new { name = "Agent" }), book = await a.Create("/cash-books", new { name = "Book", type = "debit" });
        Guid row;
        await using (var db = Db(a))
        {
            var p = new Payment { No = "V-1", Date = Day, FromType = PartyType.Customer, FromId = customer, ToType = PartyType.CashBook, ToId = book, Amount = 5 };
            db.Payments.Add(p); await db.SaveChangesAsync(); row = p.Id;
        }
        await using (var db = Db(a))
        {
            // only the kind changes, the id stays
            (await db.Payments.SingleAsync(x => x.Id == row)).FromType = PartyType.Agent;
            await Refused(db, "The selected agent was not found.");
        }
        await using (var db = Db(a))
        {
            var p = await db.Payments.SingleAsync(x => x.Id == row);
            (p.FromId, p.ToId) = (p.ToId, p.FromId); // both ids are in the row, each in the wrong place
            await Refused(db, "was not found.");
        }
        await using (var db = Db(a))
        {
            // a new row of another kind in the same save does not count either
            var c = new Customer { Name = "New" };
            db.Customers.Add(c);
            var r = Entry(customer); r.AgentId = c.Id; db.Records.Add(r);
            await Refused(db, "The selected agent was not found.");
        }
        await using (var db = Db(a))
        {
            var p = await db.Payments.SingleAsync(x => x.Id == row);
            (p.FromType, p.FromId) = (PartyType.Agent, agent);
            await db.SaveChangesAsync();
        }
    }

    [DbFact]
    public async Task New_rows_count_only_for_their_own_business()
    {
        Client a = await app.Business("A"), b = await app.Business("B");
        await using (var db = Db(a))
        {
            var c = new Customer { Name = "New, same business" };
            db.Customers.Add(c); db.Records.Add(Entry(c.Id));
            await db.SaveChangesAsync();
        }
        await using (var db = Db(a))
        {
            // the check itself must refuse it, also without the general block on foreign rows
            var c = new Customer { Name = "New, other business", TenantId = b.TenantId };
            db.Customers.Add(c);
            var r = Entry(c.Id); r.TenantId = a.TenantId; db.Records.Add(r);
            var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => ReferenceGuard.CheckAsync(db, db.ChangeTracker.Entries<TenantEntity>().ToList(), default));
            Assert.Contains("The selected customer was not found.", ex.Message);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        var foreign = await b.Create("/customers", new { name = "Saved in B" });
        await using (var other = Db(b))
        await using (var db = Db(a))
        {
            // a row of B that is already in memory, unchanged, does not count
            db.Attach(await other.Customers.SingleAsync(x => x.Id == foreign));
            db.Records.Add(Entry(foreign));
            await Refused(db, "The selected customer was not found.");
        }
        await using (var other = Db(b))
        await using (var db = Db(a))
        {
            // and it cannot be moved into A
            var c = await other.Customers.SingleAsync(x => x.Id == foreign);
            db.Attach(c); c.TenantId = a.TenantId;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        Assert.Equal(b.TenantId, await AppFixture.Sql(app.AdminDb, $"SELECT tenant_id FROM customers WHERE id = '{foreign}'"));
    }

    [DbFact]
    public async Task An_old_row_with_a_wrong_reference_can_be_edited_but_not_made_worse()
    {
        Client a = await app.Business("A"), b = await app.Business("B");
        Guid customer = await a.Create("/customers", new { name = "Customer" }), agent = await a.Create("/agents", new { name = "Agent" });
        Guid foreign = await b.Create("/agents", new { name = "Foreign" }), foreign2 = await b.Create("/agents", new { name = "Foreign 2" }), row;
        await using (var db = Db(a)) { var r = Entry(customer); db.Records.Add(r); await db.SaveChangesAsync(); row = r.Id; }
        await Spoil("records", "agent_id", foreign, row);

        await using (var db = Db(a)) { (await db.Records.SingleAsync(x => x.Id == row)).Application = "Corrected text"; await db.SaveChangesAsync(); }
        await using (var db = Db(a)) { (await db.Records.SingleAsync(x => x.Id == row)).AgentId = foreign2; await Refused(db, "The selected agent was not found."); }
        await using (var db = Db(a))
        {
            // the whole row marked as changed without its old values: nothing is known to be unchanged
            var r = await db.Records.AsNoTracking().SingleAsync(x => x.Id == row);
            db.Update(r);
            await Refused(db, "The selected agent was not found.");
        }
        await using (var db = Db(a)) { (await db.Records.SingleAsync(x => x.Id == row)).AgentId = agent; await db.SaveChangesAsync(); }
        await using (var db = Db(a)) { (await db.Records.SingleAsync(x => x.Id == row)).AgentId = foreign; await Refused(db, "The selected agent was not found."); } // once corrected, it can't come back
    }
}
