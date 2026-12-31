using ProBookz.Application;
using ProBookz.Domain.Entities;

namespace ProBookz.Tests;

/// <summary>P02-W02 and W06: which rule wins, amount steps and dates. Synthetic values from the validation workbook (PB-T08 to PB-T10).</summary>
public class ServiceRulesTests
{
    private static readonly DateOnly Jan = new(2026, 1, 1), Jun = new(2026, 6, 1), Day = new(2026, 7, 1);
    private static readonly ServiceItem Labour = new() { Name = "Labour fee", Aliases = ["Labour receipt"] }, Tawjeeh = new() { Name = "Tawjeeh", Category = "Tawjeeh" }, Tasheel = new() { Name = "Tasheel", Category = "Tasheel" };
    private static readonly ServiceItem[] Services = [Labour, Tawjeeh, Tasheel];
    private static readonly Guid Agent = Guid.NewGuid(), Customer = Guid.NewGuid(), Group = Guid.NewGuid();

    private static ServiceRule Step(decimal from, ServiceItem target, DateOnly? day = null) => new() { Kind = RuleKind.Amount, ServiceItemId = Labour.Id, FromAmount = from, TargetServiceId = target.Id, Status = RuleStatus.Approved, EffectiveFrom = day ?? Jan };
    private static ServiceRule ForAgent(ServiceItem s, Guid? agent, decimal? commission, decimal? fee = null, DateOnly? day = null, string status = RuleStatus.Approved) =>
        new() { Kind = RuleKind.Agent, ServiceItemId = s.Id, AgentId = agent, Commission = commission, AgentFee = fee, Status = status, EffectiveFrom = day ?? Jan };
    private static ServiceRule ForCustomer(ServiceItem s, Guid? customer, Guid? group, decimal? charge, decimal? discount = null) =>
        new() { Kind = RuleKind.Customer, ServiceItemId = s.Id, CustomerId = customer, GroupId = group, ServiceCharge = charge, Discount = discount, Status = RuleStatus.Approved, EffectiveFrom = Jan };
    private static RuleAnswer Ask(IReadOnlyCollection<ServiceRule> rules, string service, decimal amount = 0, DateOnly? day = null, Guid? agent = null, Guid? customer = null, Guid? group = null) =>
        ServiceRules.Resolve(Services, rules, service, amount, day ?? Day, agent, customer, group);

    [Theory]
    [InlineData("1360.84", null)]          // below the first step: no answer
    [InlineData("1360.85", "Tawjeeh")]
    [InlineData("3550.76", "Tawjeeh")]
    [InlineData("3550.77", "Tasheel")]
    [InlineData("3626.90", "Tasheel")]
    [InlineData("3626.91", "Tawjeeh")]
    [InlineData("3650.77", "Tawjeeh")]     // 3550.77 + fine 100: the literal rule. PB-Q22 decides if a fine should keep Tasheel
    [InlineData("9999999.99", "Tawjeeh")]
    public void Amount_steps(string amount, string? expected)
    {
        ServiceRule[] rules = [Step(1360.85m, Tawjeeh), Step(3550.77m, Tasheel), Step(3626.91m, Tawjeeh)];
        var a = Ask(rules, "labour RECEIPT ", decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture));
        if (expected == null) Assert.Contains("below the first step", a.Problem);
        else Assert.Equal((expected, null), (a.Service, a.Problem));
    }

    [Fact]
    public void The_special_rule_wins_per_value_and_zero_is_an_answer()
    {
        ServiceRule[] rules =
        [
            ForAgent(Tasheel, null, 60, 5), ForAgent(Tasheel, Agent, 0),
            ForCustomer(Tasheel, null, null, 100, 0), ForCustomer(Tasheel, null, Group, 90, 10), ForCustomer(Tasheel, Customer, null, 80),
        ];
        var a = Ask(rules, "Tasheel", agent: Agent, customer: Customer, group: Group);
        Assert.Equal((0m, 5m, 80m, 10m), (a.Commission, a.AgentFee, a.ServiceCharge, a.Discount)); // 0 of the agent stands; the fee comes from "every agent"; the discount from the group
        var other = Ask(rules, "Tasheel", agent: Guid.NewGuid(), customer: Guid.NewGuid());
        Assert.Equal((60m, 5m, 100m, 0m), (other.Commission, other.AgentFee, other.ServiceCharge, other.Discount));
        Assert.Null(Ask(rules, "Tasheel").Commission); // no agent: no agent rule
    }

    [Fact]
    public void Missing_is_not_zero_and_is_said()
    {
        var a = Ask([], "Tasheel", agent: Agent);
        Assert.Null(a.Commission);
        Assert.Contains(a.Notes, n => n.Contains("No commission is set"));
        Assert.Contains("not in the service list", Ask([], "Unknown job").Notes.Single());
    }

    [Fact]
    public void Dates_and_status_decide_which_version_counts()
    {
        ServiceRule[] rules = [ForAgent(Tasheel, Agent, 50), ForAgent(Tasheel, Agent, 70, day: Jun), ForAgent(Tasheel, Agent, 999, day: Day.AddDays(1)), ForAgent(Tasheel, Agent, 888, day: Jun, status: RuleStatus.Draft), ForAgent(Tasheel, Agent, 777, day: Jun, status: RuleStatus.Stopped)];
        Assert.Equal(50, Ask(rules, "Tasheel", day: Jun.AddDays(-1), agent: Agent).Commission);
        Assert.Equal(70, Ask(rules, "Tasheel", day: Jun, agent: Agent).Commission);
        Assert.Equal(70, Ask(rules, "Tasheel", agent: Agent).Commission);
        Assert.Null(Ask(rules, "Tasheel", day: Jan.AddDays(-1), agent: Agent).Commission);
        // a later version of one step replaces only that step
        ServiceRule[] steps = [Step(100, Tawjeeh), Step(200, Tasheel), Step(100, Tasheel, Jun)];
        Assert.Equal("Tawjeeh", Ask(steps, "Labour fee", 150, Jan).Service);
        Assert.Equal("Tasheel", Ask(steps, "Labour fee", 150, Jun).Service);
    }
}
