namespace ProBookz.Application.Ledger;

/// <summary>Rounding and date helpers shared by every calculation. Same behaviour as the current ProBookz.</summary>
public static class Calc
{
    public static decimal R2(decimal x) => Math.Round(x, 2, MidpointRounding.AwayFromZero);

    /// <summary>Net amount from a VAT-inclusive gross, nudged by a cent so net + VAT adds back to the gross exactly.</summary>
    public static decimal NetOfVat(decimal gross, decimal rate)
    {
        if (rate == 0) return R2(gross);
        var b0 = R2(gross * 100 / (100 + rate));
        foreach (var d in new[] { 0m, -0.01m, 0.01m, -0.02m, 0.02m })
        {
            var b = R2(b0 + d);
            if (R2(b + R2(b * rate / 100)) == R2(gross)) return b;
        }
        return b0;
    }

    public static int DaysBetween(DateOnly a, DateOnly b) => b.DayNumber - a.DayNumber;
    public static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);
    public static DateOnly MonthEnd(DateOnly d) => new(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));
    public static DateOnly MonthEnd(string yyyyMm) => MonthEnd(ParseMonth(yyyyMm));
    public static DateOnly ParseMonth(string yyyyMm) => new(int.Parse(yyyyMm[..4]), int.Parse(yyyyMm[5..7]), 1);
    public static string MonthKey(DateOnly d) => $"{d.Year:D4}-{d.Month:D2}";

    /// <summary>Day <paramref name="day"/> of month <paramref name="m0"/> (0-based, may overflow into other years), clamped to the month's length.</summary>
    public static DateOnly DueDateIn(int year, int m0, int day)
    {
        var yy = year + (int)Math.Floor(m0 / 12.0);
        var mm = ((m0 % 12) + 12) % 12 + 1;
        return new DateOnly(yy, mm, Math.Min(day, DateTime.DaysInMonth(yy, mm)));
    }

    /// <summary>Whole and part months between two dates, as in hr.ts (used for leave accrual).</summary>
    public static decimal MonthsBetween(DateOnly? a, DateOnly b)
    {
        if (a is not { } x || b < x) return 0;
        decimal m = (b.Year - x.Year) * 12 + (b.Month - x.Month);
        if (b.Day >= x.Day) return m + (b.Day - x.Day) / 30m;
        return m - 1 + (30 - x.Day + b.Day) / 30m;
    }

    public static int OverlapDays(DateOnly s, DateOnly e, DateOnly from, DateOnly to)
    {
        var a = s > from ? s : from;
        var b = e < to ? e : to;
        return b < a ? 0 : DaysBetween(a, b) + 1;
    }
}
