namespace ProBookz.Domain.Entities;

public class Leave : TenantEntity
{
    public Guid StaffId { get; set; }
    /// <summary>annual | sick | unpaid | emergency | maternity | parental | hajj | compassionate | other</summary>
    public string Type { get; set; } = "annual";
    public DateOnly Start { get; set; }
    public DateOnly End { get; set; }
    public decimal Days { get; set; }
    public string Reason { get; set; } = "";
    /// <summary>requested | approved | rejected | cancelled</summary>
    public string Status { get; set; } = "requested";
    public string DecisionNote { get; set; } = "";
}

public class Attendance : TenantEntity
{
    public Guid StaffId { get; set; }
    public DateOnly Date { get; set; }
    /// <summary>present | absent | half_day | late | leave | holiday | off</summary>
    public string Status { get; set; } = "present";
}

public class PayrollRun : TenantEntity
{
    /// <summary>yyyy-MM</summary>
    public string Month { get; set; } = "";
    /// <summary>draft | approved</summary>
    public string Status { get; set; } = "draft";
    public DateTimeOffset? ApprovedAt { get; set; }
}

public class PayrollLine : TenantEntity
{
    public Guid RunId { get; set; }
    public Guid StaffId { get; set; }
    public decimal Basic { get; set; }
    public decimal Housing { get; set; }
    public decimal Transport { get; set; }
    public decimal Food { get; set; }
    public decimal OtherAllowance { get; set; }
    public decimal AbsentDays { get; set; }
    public decimal UnpaidLeaveDays { get; set; }
    public decimal OvertimeHours { get; set; }
    public decimal Bonus { get; set; }
    public decimal OtherAddition { get; set; }
    public decimal CommissionAmount { get; set; }
    public decimal AdvanceRecovery { get; set; }
    public decimal Fines { get; set; }
    public decimal OtherDeduction { get; set; }
    public string PayMethod { get; set; } = "cash";
    public decimal AbsenceDeduction { get; set; }
    public decimal OvertimeAmount { get; set; }
    public decimal Net { get; set; }
    public decimal RoundingAdjust { get; set; }
}
