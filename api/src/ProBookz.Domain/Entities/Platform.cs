namespace ProBookz.Domain.Entities;

/// <summary>A business that subscribes to ProBookz.</summary>
public class Tenant : Entity
{
    public string Name { get; set; } = "";
    public string Plan { get; set; } = Plans.Full;
    /// <summary>trial | active | suspended</summary>
    public string Status { get; set; } = "trial";
    public DateOnly? TrialEndsOn { get; set; }
    public DateOnly? PaidUntil { get; set; }
    public string Country { get; set; } = "AE";
    public string AdminNote { get; set; } = "";
    /// <summary>The next day on which an approved settings change starts (SettingsService.ApplyDueAsync).</summary>
    public DateOnly? NextSettingsOn { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class User : Entity
{
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool IsSuperAdmin { get; set; }
    /// <summary>Goes up when the password changes. Access tokens made before that stop working at once.</summary>
    public int SessionVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastLoginAt { get; set; }
}

/// <summary>User × tenant × role. A user can work in several businesses.</summary>
public class Membership : Entity
{
    public Guid UserId { get; set; }
    public Guid TenantId { get; set; }
    public string Role { get; set; } = Roles.Staff;
    /// <summary>Links the login to the staff file (for My leave, payslips, work items).</summary>
    public Guid? StaffId { get; set; }
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Invitation : Entity
{
    public Guid TenantId { get; set; }
    public string Email { get; set; } = "";
    public string Role { get; set; } = Roles.Staff;
    public Guid? StaffId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public Guid InvitedBy { get; set; }
}

public class RefreshToken : Entity
{
    public Guid UserId { get; set; }
    public Guid TenantId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public class AuditLog : TenantEntity
{
    public Guid? UserId { get; set; }
    /// <summary>created | updated | deleted</summary>
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }
    /// <summary>JSON of changed values (old → new).</summary>
    public string Changes { get; set; } = "{}";
}

/// <summary>
/// The answer to a saving request that came with an Idempotency-Key. The same key again gives the same answer and saves nothing (GAP-027).
/// Written in the same transaction as the data, kept for 30 days, not part of the backup.
/// </summary>
public class SavedRequest : TenantEntity
{
    public string Key { get; set; } = "";
    public Guid? UserId { get; set; }
    /// <summary>Path and SHA-256 of the body: another request with this key is refused.</summary>
    public string Request { get; set; } = "";
    public int Status { get; set; }
    public string Response { get; set; } = "";
}

/// <summary>Per-tenant document numbers (INV, QUO, PAY, BILL, ADJ, ENQ). Incremented atomically in SQL.</summary>
public class NumberSeries
{
    public Guid TenantId { get; set; }
    public string Series { get; set; } = "";
    public int NextValue { get; set; }
}

/// <summary>One-time password reset link, made by the super admin or a business owner (no email service yet).</summary>
public class PasswordReset : Entity
{
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
