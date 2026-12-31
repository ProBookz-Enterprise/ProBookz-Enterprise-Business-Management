using ProBookz.Domain.Entities;

namespace ProBookz.Application;

/// <summary>What the rules say for one job. A null value means that no rule sets it. Problem: the job can't be saved by rule.</summary>
public sealed record RuleAnswer(Guid? ServiceId, string Service, string Category, decimal? ServiceCharge, decimal? Discount, decimal? Commission, decimal? AgentFee,
    List<Guid> RuleIds, List<string> Notes, string? Problem);

/// <summary>
/// Chooses price and commission rules. Plain functions over loaded data, so every case can be tested without a database.
/// Order: 1. the amount decides the service (highest "from" that is not above the govt fee); 2. customer rules: customer, then group, then everybody;
/// 3. agent rules: this agent, then every agent. Per value, the most special rule that sets it wins; of two dates the later one that has started.
/// Provisional until PB-Q21 and PB-Q22 are answered: the date is the entry date, and a fine that is part of the govt fee counts in the amount.
/// </summary>
public static class ServiceRules
{
    public static RuleAnswer Resolve(IReadOnlyCollection<ServiceItem> services, IReadOnlyCollection<ServiceRule> rules, string service, decimal amount, DateOnly date,
        Guid? agentId, Guid? customerId, Guid? groupId)
    {
        var notes = new List<string>();
        var used = new List<Guid>();
        var item = Find(services, service);
        if (item == null) return new(null, service.Trim(), "", null, null, null, null, used, [$"“{service.Trim()}” is not in the service list, so no rule applies."], null);

        var live = rules.Where(r => r.Status == RuleStatus.Approved && r.EffectiveFrom <= date).ToList();
        var steps = live.Where(r => r.Kind == RuleKind.Amount && r.ServiceItemId == item.Id)
            .GroupBy(r => r.FromAmount).Select(g => g.MaxBy(r => r.EffectiveFrom)!).OrderBy(r => r.FromAmount).ToList();
        if (steps.Count > 0)
        {
            var step = steps.LastOrDefault(r => r.FromAmount <= amount);
            if (step == null)
                return new(item.Id, item.Name, item.Category, null, null, null, null, used, notes, $"The govt fee {amount:N2} is below the first step ({steps[0].FromAmount:N2}) of {item.Name}. No rule covers it.");
            var target = services.FirstOrDefault(s => s.Id == step.TargetServiceId);
            if (target == null) return new(item.Id, item.Name, item.Category, null, null, null, null, used, notes, $"The amount rule of {item.Name} points to a service that no longer exists.");
            used.Add(step.Id);
            notes.Add($"Govt fee {amount:N2} (from {step.FromAmount:N2}) counts as {target.Name}.");
            item = target;
        }

        // the most special scope first; inside a scope the latest rule that has started
        decimal? pick(IEnumerable<ServiceRule[]> scopes, Func<ServiceRule, decimal?> value)
        {
            foreach (var scope in scopes)
                if (scope.MaxBy(r => r.EffectiveFrom) is { } r && value(r) is { } v)
                {
                    if (!used.Contains(r.Id)) used.Add(r.Id);
                    return v;
                }
            return null;
        }
        var mine = live.Where(r => r.ServiceItemId == item.Id).ToList();
        ServiceRule[] of(string kind, Func<ServiceRule, bool> f) => mine.Where(r => r.Kind == kind && f(r)).ToArray();
        ServiceRule[][] customer =
        [
            customerId == null ? [] : of(RuleKind.Customer, r => r.CustomerId == customerId),
            groupId == null ? [] : of(RuleKind.Customer, r => r.CustomerId == null && r.GroupId == groupId),
            of(RuleKind.Customer, r => r.CustomerId == null && r.GroupId == null),
        ];
        ServiceRule[][] agent = agentId == null ? [] : [of(RuleKind.Agent, r => r.AgentId == agentId), of(RuleKind.Agent, r => r.AgentId == null)];

        decimal? charge = pick(customer, r => r.ServiceCharge), discount = pick(customer, r => r.Discount), commission = pick(agent, r => r.Commission), fee = pick(agent, r => r.AgentFee);
        if (agentId != null && commission == null) notes.Add($"No commission is set for {item.Name}, so 0 is used.");
        if (agentId != null && fee == null) notes.Add($"No agent fee is set for {item.Name}, so 0 is used.");
        return new(item.Id, item.Name, item.Category, charge, discount, commission, fee, used, notes, null);
    }

    public static ServiceItem? Find(IEnumerable<ServiceItem> services, string name)
    {
        var n = name.Trim();
        return services.FirstOrDefault(s => s.ArchivedAt == null && (string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase) || s.Aliases.Contains(n, StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>Letters and digits only, so "Visa  Renewal" and "visa-renewal" are seen as the same name.</summary>
    public static string Key(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
