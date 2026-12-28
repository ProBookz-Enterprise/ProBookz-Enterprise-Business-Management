using ProBookz.Domain.Entities;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Application.Ledger;

public sealed record LeaveBalanceModel(decimal Accrued, decimal Taken, decimal Planned, decimal Balance, decimal AfterPlanned);
public sealed record GratuityModel(decimal Years, int UnpaidDays, decimal Amount, bool Eligible);

/// <summary>Port of hr.ts — UAE payroll rules used by the current ProBookz.</summary>
public static class Hr
{
    public static decimal MonthlyGross(decimal basic, decimal housing, decimal transport, decimal food, decimal other) =>
        R2(basic + housing + transport + food + other);
    public static decimal MonthlyGross(Staff s) => MonthlyGross(s.Basic, s.Housing, s.Transport, s.Food, s.OtherAllowance);
    public static decimal MonthlyGross(PayrollLine l) => MonthlyGross(l.Basic, l.Housing, l.Transport, l.Food, l.OtherAllowance);

    public static decimal AdvanceOutstanding(Staff s, IEnumerable<Expense> expenses)
    {
        var list = expenses.Where(e => e.HrStaffId == s.Id).ToList();
        var given = list.Where(e => e.HrKind == "advance").Sum(e => e.Amount);
        var recovered = list.Where(e => e.HrKind == "salary").Sum(e => e.AdvanceRecovered);
        return R2(s.AdvanceOpening + given - recovered);
    }

    /// <summary>A day = gross / 30. Overtime on basic: basic / 30 / hours-per-day × rate × hours.</summary>
    public static PayrollLine ComputeLine(PayrollLine l, TenantSettings hs)
    {
        var gross = MonthlyGross(l);
        l.AbsenceDeduction = R2(gross / 30 * (l.AbsentDays + l.UnpaidLeaveDays));
        var hours = hs.HrWorkHoursPerDay > 0 ? hs.HrWorkHoursPerDay : 8;
        l.OvertimeAmount = R2(l.Basic / 30 / hours * hs.HrOvertimeRate * l.OvertimeHours);
        var raw = gross - l.AbsenceDeduction + l.OvertimeAmount + l.Bonus + l.OtherAddition + l.CommissionAmount - l.AdvanceRecovery - l.Fines - l.OtherDeduction;
        var net = Math.Max(0, hs.HrRounding > 0 ? Math.Round(raw / hs.HrRounding, MidpointRounding.AwayFromZero) * hs.HrRounding : R2(raw));
        l.Net = R2(net);
        l.RoundingAdjust = R2(net - raw);
        return l;
    }

    public static LeaveBalanceModel LeaveBalance(Staff st, IEnumerable<Leave> leave, DateOnly asOf)
    {
        decimal accrued = 0;
        DateOnly? since = null;
        var ald = st.AnnualLeaveDays > 0 ? st.AnnualLeaveDays : 30;
        if (st.LeaveOpeningDate is { } od)
        {
            since = od;
            accrued = st.LeaveOpeningDays + ald * MonthsBetween(od, asOf) / 12;
        }
        else if (st.JoiningDate is { } jd)
        {
            var m = MonthsBetween(jd, asOf);
            accrued = m >= 12 ? ald * m / 12 : m >= 6 ? 2 * Math.Floor(m) : 0;
        }
        var annual = leave.Where(x => x.StaffId == st.Id && x.Type == "annual" && x.Status == "approved" && (since == null || x.Start >= since)).ToList();
        var taken = annual.Where(x => x.Start <= asOf).Sum(x => x.Days);
        var planned = annual.Where(x => x.Start > asOf).Sum(x => x.Days);
        return new LeaveBalanceModel(R2(accrued), taken, planned, R2(accrued - taken), R2(accrued - taken - planned));
    }

    /// <summary>UAE Decree-Law 33/2021: 21 days' basic a year for the first 5 years, 30 after; unpaid leave excluded; max 2 years' basic.</summary>
    public static GratuityModel Gratuity(Staff st, IEnumerable<Leave> leave, DateOnly asOf)
    {
        if (st.JoiningDate is not { } jd || asOf < jd) return new(0, 0, 0, false);
        var unpaid = leave.Where(x => x.StaffId == st.Id && x.Type == "unpaid" && x.Status == "approved" && x.Start <= asOf)
            .Sum(x => OverlapDays(x.Start, x.End, jd, asOf));
        var years = Math.Max(0, (DaysBetween(jd, asOf) + 1 - unpaid) / 365m);
        if (years < 1) return new(years, unpaid, 0, false);
        var day = st.Basic / 30;
        var amount = Math.Min(day * 21 * Math.Min(years, 5) + day * 30 * Math.Max(0, years - 5), st.Basic * 24);
        return new(years, unpaid, R2(amount), true);
    }

    /// <summary>Unpaid-leave days in a month, used when generating payroll.</summary>
    public static int UnpaidLeaveDays(Guid staffId, IEnumerable<Leave> leave, DateOnly from, DateOnly to) =>
        leave.Where(l => l.StaffId == staffId && l.Type == "unpaid" && l.Status == "approved").Sum(l => OverlapDays(l.Start, l.End, from, to));
}
