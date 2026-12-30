using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using ProBookz.Domain;

namespace ProBookz.Tests;

/// <summary>Fails when somebody adds a column that points to another table but forgets the check that it belongs to the same business.</summary>
public class ReferenceGuardTests
{
    // set by the server from the signed-in user, or a link that has its own check
    private static readonly HashSet<string> NotFromTheUser =
    [
        "AuditLog.UserId", "AuditLog.EntityId", "Reminder.UserId", "StoredFile.OwnerId", "StoredFile.UploadedBy", "InvoiceLine.InvoiceId", "PaymentAllocation.PaymentId",
        "PaymentAllocation.TargetId", // checked against bills and entries (ReferenceGuard.AllocationTargets)
        "Invoice.FromQuoteId", "Invoice.ConvertedToId", "Record.InvoiceLineId", "Adjustment.DecidedBy",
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
        Assert.Contains(ReferenceGuard.References(e), r => r.Id == id);
    }
}
