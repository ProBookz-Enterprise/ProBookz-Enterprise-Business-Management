using ProBookz.Domain.Entities;

namespace ProBookz.Application;

/// <summary>
/// The amounts an entry may hold, for every way of saving one (GAP-002, GAP-018). Only new or changed amounts are checked, so an old row
/// with a wrong amount can still be opened, corrected and approved.
/// </summary>
public static class EntryRules
{
    /// <summary>Money is stored with two decimals; more than this is a typing mistake.</summary>
    public const decimal Max = 999_999_999.99m;

    private static readonly (string Name, Func<Record, decimal> Of)[] Amounts =
    [
        ("government fee", r => r.Amount), ("service charge", r => r.ServiceCharge), ("discount", r => r.CusDiscount),
        ("agent commission", r => r.AgentCommission), ("agent fee", r => r.AgentFee),
    ];

    /// <summary>What is wrong with the amounts, or null. <paramref name="old"/> is the saved row, null for a new one.</summary>
    public static string? Problem(Record r, Record? old)
    {
        foreach (var (name, of) in Amounts)
        {
            if (old != null && of(old) == of(r)) continue;
            if (of(r) < 0) return $"The {name} can't be negative. To take an entry back, reject or delete it.";
            if (of(r) > Max) return $"The {name} is too large.";
        }
        // PB-D05, PB-D08: nobody has decided what a discount above the service charge means for VAT, so nothing is guessed. Without VAT it stays possible.
        if (r.VatAmount < 0 && old?.VatAmount != r.VatAmount)
            return "VAT would be negative, because the discount is more than the service charge. The rule for this case is not decided yet, so it can't be saved with VAT.";
        return null;
    }
}
