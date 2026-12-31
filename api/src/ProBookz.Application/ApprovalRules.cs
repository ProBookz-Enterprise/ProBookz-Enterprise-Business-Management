using ProBookz.Domain;
using ProBookz.Domain.Entities;

namespace ProBookz.Application;

/// <summary>What an approval stands for: who, what, when and all money of the entry. Finishing the work, due dates and the employee can still change after it.</summary>
public static class ApprovalRules
{
    private static readonly (string Name, Func<Record, object?> Of)[] Covered =
    [
        ("date", r => r.Date), ("customer", r => r.CustomerId), ("staff", r => r.StaffId), ("service", r => r.Application), ("application no", r => r.ApplicationNo),
        ("government fee", r => r.Amount), ("paid from", r => r.CashBookId), ("agent", r => r.AgentId), ("discount", r => r.CusDiscount), ("service charge", r => r.ServiceCharge),
        ("VAT", r => r.VatAmount), ("agent commission", r => r.AgentCommission), ("agent fee", r => r.AgentFee),
    ];

    /// <summary>The approved facts that are different now.</summary>
    public static List<string> Changed(Record old, Record now) => Covered.Where(c => !Equals(c.Of(old), c.Of(now))).Select(c => c.Name).ToList();

    /// <summary>An approved entry was changed and still says "approved".</summary>
    public static bool Breaks(Record old, Record now) =>
        old.Status == now.Status && old.Status is RecordStatus.ManagerApproved or RecordStatus.CfoApproved && Changed(old, now).Count > 0;

    public static string Locked(string txnNo) => $"{txnNo} has the final approval and is locked. The owner or CFO can reopen it with a reason; then it needs both approvals again.";
}
