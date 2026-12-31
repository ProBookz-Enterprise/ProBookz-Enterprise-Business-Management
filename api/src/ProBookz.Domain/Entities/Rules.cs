namespace ProBookz.Domain.Entities;

/// <summary>One service the business offers. Old entries keep their own text, so a new name never changes history.</summary>
public class ServiceItem : TenantEntity, IArchivable
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    /// <summary>Other spellings that mean this service.</summary>
    public List<string> Aliases { get; set; } = [];
    public string Note { get; set; } = "";
    public DateTimeOffset? ArchivedAt { get; set; }
    public string ArchiveReason { get; set; } = "";
}

/// <summary>
/// A price or commission rule. An approved rule is never edited: a new rule with a later date replaces it, so it stays clear which rule was used.
/// A value that is null is "not set" and the next, more general rule is asked; 0 is a real answer.
/// </summary>
public class ServiceRule : TenantEntity
{
    /// <summary>agent (what the agent gives us and charges us) | customer (what the customer pays or gets) | amount (govt fee decides the service)</summary>
    public string Kind { get; set; } = RuleKind.Agent;
    public Guid ServiceItemId { get; set; }
    /// <summary>agent rules: empty = every agent</summary>
    public Guid? AgentId { get; set; }
    /// <summary>customer rules: a customer, or a group, or neither = every customer</summary>
    public Guid? CustomerId { get; set; }
    public Guid? GroupId { get; set; }

    public decimal? Commission { get; set; }
    public decimal? AgentFee { get; set; }
    public decimal? ServiceCharge { get; set; }
    public decimal? Discount { get; set; }

    /// <summary>amount rules: from this govt fee up to the next rule, the work counts as <see cref="TargetServiceId"/></summary>
    public decimal? FromAmount { get; set; }
    public Guid? TargetServiceId { get; set; }

    public DateOnly EffectiveFrom { get; set; }
    /// <summary>draft | approved | stopped</summary>
    public string Status { get; set; } = RuleStatus.Draft;
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string Note { get; set; } = "";
}

public static class RuleKind
{
    public const string Agent = "agent";
    public const string Customer = "customer";
    public const string Amount = "amount";
}

public static class RuleStatus
{
    public const string Draft = "draft";
    public const string Approved = "approved";
    public const string Stopped = "stopped";
}

/// <summary>One saved set of opening balances, or one later correction. Rows are only added (database trigger).</summary>
public class OpeningBatch : TenantEntity
{
    /// <summary>batch | correction | date</summary>
    public string Kind { get; set; } = "batch";
    public DateOnly OpeningDate { get; set; }
    /// <summary>Fingerprint of the exact previewed rows; the same preview can be saved only once.</summary>
    public string Hash { get; set; } = "";
    public int Accounts { get; set; }
    public decimal OwesUs { get; set; }
    public decimal WeOwe { get; set; }
    /// <summary>Cash, bank and cash held by staff.</summary>
    public decimal Cash { get; set; }
    public decimal Capital { get; set; }
    public string Reason { get; set; } = "";
    public Guid? SavedBy { get; set; }
    public string SavedByName { get; set; } = "";
    public List<OpeningRow> Rows { get; set; } = [];
}

public class OpeningRow
{
    /// <summary>customer | agent | cash | card | loan | partner | staff | company</summary>
    public string Type { get; set; } = "";
    public Guid AccountId { get; set; }
    public string Name { get; set; } = "";
    public bool Added { get; set; }
    public decimal OldOwesUs { get; set; }
    public decimal OldWeOwe { get; set; }
    public decimal OldBalance { get; set; }
    public decimal OwesUs { get; set; }
    public decimal WeOwe { get; set; }
    public decimal Balance { get; set; }
    public decimal? Limit { get; set; }
}

/// <summary>One change of the settings: who asked, who approved, from which day, old and new values.</summary>
public class SettingsRevision : TenantEntity
{
    /// <summary>Set when it is applied; 0 before that.</summary>
    public int Version { get; set; }
    /// <summary>proposed | scheduled | applied | rejected | cancelled</summary>
    public string Status { get; set; } = "proposed";
    public DateOnly EffectiveFrom { get; set; }
    /// <summary>JSON: field → { from, to }</summary>
    public string Changes { get; set; } = "{}";
    public string Reason { get; set; } = "";
    public Guid? ProposedBy { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
    public string DecisionNote { get; set; } = "";
}
