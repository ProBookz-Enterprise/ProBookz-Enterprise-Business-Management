namespace ProBookz.Application;

/// <summary>The signed-in user and the business they are working in (from the JWT).</summary>
public interface ITenantContext
{
    Guid TenantId { get; }
    Guid? UserId { get; }
    string Role { get; }
    string Plan { get; }
    bool IsSuperAdmin { get; }
    Guid? StaffId { get; }
}

public sealed class FixedTenantContext(Guid tenantId, Guid? userId = null, string role = "owner", string plan = "full") : ITenantContext
{
    public Guid TenantId { get; } = tenantId;
    public Guid? UserId { get; } = userId;
    public string Role { get; } = role;
    public string Plan { get; } = plan;
    public bool IsSuperAdmin => false;
    public Guid? StaffId => null;
}

/// <summary>Thrown for business-rule failures; the API turns it into a 400 with the message.</summary>
public sealed class BusinessRuleException(string message) : Exception(message);
