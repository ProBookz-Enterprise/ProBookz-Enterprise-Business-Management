using System.Text;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Api.Features;

public static class HrEndpoints
{
    public sealed record AttendanceInput(Guid StaffId, DateOnly Date, string Status);
    public sealed record LeaveInput(Guid StaffId, string Type, DateOnly Start, DateOnly End, string? Reason);
    public sealed record DecisionInput(string? Note);
    public sealed record PayLineInput(decimal AbsentDays, decimal UnpaidLeaveDays, decimal OvertimeHours, decimal Bonus, decimal OtherAddition,
        decimal CommissionAmount, decimal AdvanceRecovery, decimal Fines, decimal OtherDeduction, string? PayMethod);
    public sealed record PaySalaryInput(Guid From, DateOnly? Date);
    public sealed record PayAllInput(Guid From, DateOnly? Date, string? Method);

    private static readonly string[] AttendanceStatuses = ["present", "absent", "half_day", "late", "leave", "holiday", "off"];
    private static readonly string[] LeaveTypes = ["annual", "sick", "unpaid", "emergency", "maternity", "parental", "hajj", "compassionate", "other"];

    public static void MapHrEndpoints(this RouteGroupBuilder t)
    {
        var g = t.MapGroup("/hr").RequireModule("hr").WithTags("HR");

        // ---------- people overview ----------
        g.MapGet("/staff-overview", async (LedgerLoader loader, ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            // staff and PRO see their own file only (GAP-016)
            return l.S.Staff.Where(s => Roles.Finance.Contains(tc.Role) || s.Id == tc.StaffId).OrderBy(s => s.Status).ThenBy(s => s.Name).Select(s => new
            {
                s.Id, s.Name, s.Designation, s.DepartmentId, s.Status, s.JoiningDate, s.PayMethod,
                gross = Hr.MonthlyGross(s), leave = Hr.LeaveBalance(s, l.S.Leave, l.Today), gratuity = Hr.Gratuity(s, l.S.Leave, l.Today),
                advance = Hr.AdvanceOutstanding(s, l.S.Expenses),
                documents = Ledger.StaffDocs(s).Select(d => new { d.Label, d.Date, days = DaysBetween(l.Today, d.Date) }),
                onLeaveToday = l.S.Leave.Any(x => x.StaffId == s.Id && x.Status == "approved" && x.Start <= l.Today && x.End >= l.Today),
            }).ToList();
        });

        g.MapGet("/staff/{id:guid}/gratuity", async (Guid id, DateOnly? asOf, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var s = l.S.Staff.FirstOrDefault(x => x.Id == id);
            return s == null ? Results.NotFound() : Results.Ok(Hr.Gratuity(s, l.S.Leave, asOf ?? s.LeavingDate ?? l.Today));
        }).RequireRoles(Roles.Finance);

        // ---------- attendance ----------
        g.MapGet("/attendance", async (string month, AppDbContext db, ITenantContext tc) =>
        {
            var ms = ParseMonth(month); var me = MonthEnd(ms);
            var all = Roles.Finance.Contains(tc.Role); var own = tc.StaffId;
            return await db.Attendance.AsNoTracking().Where(a => a.Date >= ms && a.Date <= me && (all || a.StaffId == own)).ToListAsync();
        });

        g.MapPost("/attendance", async (List<AttendanceInput> items, AppDbContext db) =>
        {
            Db.Require(items.All(i => AttendanceStatuses.Contains(i.Status) || i.Status == ""), "Unknown attendance status.");
            foreach (var i in items)
            {
                var a = await db.Attendance.FirstOrDefaultAsync(x => x.StaffId == i.StaffId && x.Date == i.Date);
                if (i.Status == "") { if (a != null) db.Attendance.Remove(a); continue; }
                if (a == null) db.Attendance.Add(new Attendance { StaffId = i.StaffId, Date = i.Date, Status = i.Status });
                else a.Status = i.Status;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { saved = items.Count });
        }).RequireRoles(Roles.Managers);

        // ---------- leave ----------
        g.MapGet("/leave", async (AppDbContext db, ITenantContext tc) =>
        {
            var q = db.Leave.AsNoTracking();
            if (tc.Role is Roles.Staff or Roles.Pro) q = q.Where(x => x.StaffId == tc.StaffId); // no linked staff file: nothing
            return await q.OrderByDescending(x => x.Start).ToListAsync();
        });

        g.MapPost("/leave", async (LeaveInput input, AppDbContext db, ITenantContext tc) =>
        {
            Db.Require(LeaveTypes.Contains(input.Type), "Unknown leave type.");
            Db.Require(input.End >= input.Start, "The end date can't be before the start date.");
            if (tc.Role is Roles.Staff or Roles.Pro) Db.Require(tc.StaffId == input.StaffId, "You can only request leave for yourself.");
            Db.Require(!await db.Leave.AnyAsync(x => x.StaffId == input.StaffId && x.Status != "rejected" && x.Status != "cancelled" && x.Start <= input.End && x.End >= input.Start),
                "This staff member already has leave on these dates.");
            var lv = new Leave { StaffId = input.StaffId, Type = input.Type, Start = input.Start, End = input.End, Days = DaysBetween(input.Start, input.End) + 1, Reason = input.Reason ?? "" };
            db.Leave.Add(lv);
            await db.SaveChangesAsync();
            return Results.Ok(lv);
        });

        g.MapPost("/leave/{id:guid}/{decision:regex(^(approve|reject|cancel)$)}", async (Guid id, string decision, DecisionInput d, AppDbContext db) =>
        {
            var lv = await db.Leave.GetAsync(id, "Leave");
            var settings = await db.SettingsAsync();
            if (decision == "approve")
            {
                Db.Require(lv.Status == "requested", "Only requested leave can be approved.");
                var max = settings.HrMaxOnLeave > 0 ? settings.HrMaxOnLeave : 1;
                var overlapping = await db.Leave.CountAsync(x => x.Id != id && x.StaffId != lv.StaffId && x.Status == "approved" && x.Start <= lv.End && x.End >= lv.Start);
                Db.Require(overlapping < max, $"{overlapping} other staff are already on leave in these dates (limit {max}). Change the dates or raise the limit in Settings.");
            }
            lv.Status = decision switch { "approve" => "approved", "reject" => "rejected", _ => "cancelled" };
            lv.DecisionNote = d.Note ?? "";
            await db.SaveChangesAsync();
            return Results.Ok(lv);
        }).RequireRoles(Roles.Managers);

        // ---------- payroll ----------
        var p = t.MapGroup("/payroll").RequireModule("payroll").RequireRoles(Roles.Finance).SaveOnce().WithTags("Payroll");

        p.MapGet("", async (AppDbContext db) => await db.PayrollRuns.AsNoTracking().OrderByDescending(r => r.Month).ToListAsync());

        p.MapGet("/{id:guid}", async (Guid id, LedgerLoader loader, AppDbContext db) =>
        {
            var run = await db.PayrollRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
            if (run == null) return Results.NotFound();
            var lines = await db.PayrollLines.AsNoTracking().Where(x => x.RunId == id).ToListAsync();
            var l = await loader.LoadAsync();
            return Results.Ok(new
            {
                run,
                lines = lines.Select(x => new { line = x, staff = l.PartyName(PartyType.Staff, x.StaffId), gross = Hr.MonthlyGross(x), paid = Paid(l, x.Id) })
                    .OrderBy(x => x.staff).ToList(),
                total = R2(lines.Sum(x => x.Net)),
            });
        });

        // Creates (or tops up) the payroll for a month: one line per staff working that month.
        p.MapPost("/{month:regex(^\\d{{4}}-\\d{{2}}$)}", async (string month, AppDbContext db, LedgerLoader loader) =>
        {
            var settings = await db.SettingsAsync();
            var l = await loader.LoadAsync();
            var ms = ParseMonth(month); var me = MonthEnd(ms);
            var run = await db.PayrollRuns.FirstOrDefaultAsync(r => r.Month == month);
            if (run == null) { run = new PayrollRun { Month = month }; db.PayrollRuns.Add(run); }
            Db.Require(run.Status == "draft", "This payroll is approved. Move it back to draft to add staff.");
            var existing = await db.PayrollLines.Where(x => x.RunId == run.Id).Select(x => x.StaffId).ToListAsync();
            var att = await db.Attendance.AsNoTracking().Where(a => a.Date >= ms && a.Date <= me).ToListAsync();
            var added = 0;
            foreach (var s in l.S.Staff)
            {
                if (s.JoiningDate > me) continue;
                if (s.Status == "left" && s.LeavingDate < ms) continue;
                if (existing.Contains(s.Id)) continue;
                var mine = att.Where(a => a.StaffId == s.Id).ToList();
                var absent = mine.Count(a => a.Status == "absent") + 0.5m * mine.Count(a => a.Status == "half_day");
                var notYet = s.JoiningDate is { } jd && jd > ms ? DaysBetween(ms, jd) : 0;
                var gone = s.Status == "left" && s.LeavingDate is { } ld && ld < me ? DaysBetween(ld, me) : 0;
                var line = new PayrollLine
                {
                    RunId = run.Id, StaffId = s.Id, Basic = s.Basic, Housing = s.Housing, Transport = s.Transport, Food = s.Food, OtherAllowance = s.OtherAllowance,
                    AbsentDays = absent + notYet + gone, UnpaidLeaveDays = Hr.UnpaidLeaveDays(s.Id, l.S.Leave, ms, me),
                    AdvanceRecovery = R2(Math.Min(s.AdvanceMonthlyRecovery, Hr.AdvanceOutstanding(s, l.S.Expenses))), PayMethod = s.PayMethod,
                };
                Hr.ComputeLine(line, settings);
                db.PayrollLines.Add(line);
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { run, added });
        });

        p.MapPut("/lines/{id:guid}", async (Guid id, PayLineInput input, AppDbContext db) =>
        {
            var line = await db.PayrollLines.GetAsync(id, "Payroll line");
            var run = await db.PayrollRuns.GetAsync(line.RunId, "Payroll");
            Db.Require(run.Status == "draft", "This payroll is approved and can't be edited.");
            Db.Require(new[] { input.AbsentDays, input.UnpaidLeaveDays, input.OvertimeHours, input.Bonus, input.OtherAddition, input.CommissionAmount, input.AdvanceRecovery, input.Fines, input.OtherDeduction }.All(x => x >= 0), "Values can't be negative.");
            line.AbsentDays = R2(input.AbsentDays); line.UnpaidLeaveDays = R2(input.UnpaidLeaveDays); line.OvertimeHours = R2(input.OvertimeHours);
            line.Bonus = R2(input.Bonus); line.OtherAddition = R2(input.OtherAddition); line.CommissionAmount = R2(input.CommissionAmount);
            line.AdvanceRecovery = R2(input.AdvanceRecovery); line.Fines = R2(input.Fines); line.OtherDeduction = R2(input.OtherDeduction);
            if (input.PayMethod is "cash" or "bank" or "wps") line.PayMethod = input.PayMethod;
            Hr.ComputeLine(line, await db.SettingsAsync());
            await db.SaveChangesAsync();
            return Results.Ok(line);
        });

        p.MapDelete("/lines/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            var line = await db.PayrollLines.GetAsync(id, "Payroll line");
            Db.Require((await db.PayrollRuns.GetAsync(line.RunId)).Status == "draft", "This payroll is approved.");
            Db.Require(!await db.Expenses.AnyAsync(e => e.PayrollLineId == id), "This salary is already paid.");
            db.PayrollLines.Remove(line);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        p.MapPost("/{id:guid}/approve", async (Guid id, AppDbContext db) =>
        {
            var run = await db.PayrollRuns.GetAsync(id, "Payroll");
            run.Status = "approved"; run.ApprovedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(run);
        }).RequireRoles([Roles.Owner, Roles.Cfo]);

        p.MapPost("/{id:guid}/unapprove", async (Guid id, AppDbContext db) =>
        {
            var run = await db.PayrollRuns.GetAsync(id, "Payroll");
            var ids = await db.PayrollLines.Where(x => x.RunId == id).Select(x => x.Id).ToListAsync();
            Db.Require(!await db.Expenses.AnyAsync(e => e.PayrollLineId != null && ids.Contains(e.PayrollLineId.Value)),
                "Salaries in this payroll are already paid — delete those payments (Expenses) first.");
            run.Status = "draft"; run.ApprovedAt = null;
            await db.SaveChangesAsync();
            return Results.Ok(run);
        }).RequireRoles([Roles.Owner, Roles.Cfo]);

        p.MapDelete("/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            var run = await db.PayrollRuns.GetAsync(id, "Payroll");
            Db.Require(run.Status == "draft", "Move the payroll back to draft first.");
            var lines = await db.PayrollLines.Where(x => x.RunId == id).ToListAsync();
            var ids = lines.Select(x => x.Id).ToList();
            Db.Require(!await db.Expenses.AnyAsync(e => e.PayrollLineId != null && ids.Contains(e.PayrollLineId.Value)), "Some salaries are already paid.");
            db.PayrollLines.RemoveRange(lines);
            db.PayrollRuns.Remove(run);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRoles([Roles.Owner, Roles.Cfo]);

        p.MapPost("/lines/{id:guid}/pay", async (Guid id, PaySalaryInput input, AppDbContext db, LedgerLoader loader, MoneyService money) =>
        {
            var line = await db.PayrollLines.GetAsync(id, "Payroll line");
            var run = await db.PayrollRuns.GetAsync(line.RunId, "Payroll");
            Db.Require(run.Status == "approved", "Approve the payroll before paying salaries.");
            var l = await loader.LoadAsync();
            var e = PaySalary(l, line, run, input.From, input.Date ?? l.Today, money);
            Db.Require(e != null, "This salary is already paid.");
            await db.SaveChangesAsync();
            return Results.Ok(e);
        });

        p.MapPost("/{id:guid}/pay-all", async (Guid id, PayAllInput input, AppDbContext db, LedgerLoader loader, MoneyService money) =>
        {
            var run = await db.PayrollRuns.GetAsync(id, "Payroll");
            Db.Require(run.Status == "approved", "Approve the payroll before paying salaries.");
            var l = await loader.LoadAsync();
            var lines = await db.PayrollLines.Where(x => x.RunId == id && (input.Method == null || x.PayMethod == input.Method)).ToListAsync();
            var count = lines.Count(line => PaySalary(l, line, run, input.From, input.Date ?? l.Today, money) != null);
            await db.SaveChangesAsync();
            return Results.Ok(new { paid = count });
        });

        p.MapGet("/{id:guid}/sif", async (Guid id, AppDbContext db, LedgerLoader loader) =>
        {
            var run = await db.PayrollRuns.GetAsync(id, "Payroll");
            var l = await loader.LoadAsync();
            var hs = l.S.Settings;
            var lines = await db.PayrollLines.AsNoTracking().Where(x => x.RunId == id && x.PayMethod == "wps").ToListAsync();
            Db.Require(lines.Count > 0, "No staff in this payroll is paid by WPS (set 'Salary paid by' on the staff page).");
            var ms = ParseMonth(run.Month); var me = MonthEnd(ms);
            var sb = new StringBuilder();
            foreach (var x in lines)
            {
                var s = l.S.Staff.First(st => st.Id == x.StaffId);
                var fixedPay = R2(Hr.MonthlyGross(x) - x.AbsenceDeduction);
                var variable = Math.Max(0, R2(x.Net - fixedPay));
                var days = me.Day - x.AbsentDays - x.UnpaidLeaveDays;
                sb.Append(string.Join(",", "EDR", s.WpsPersonId, s.WpsAgentRouting, s.Iban, ms.ToString("yyyy-MM-dd"), me.ToString("yyyy-MM-dd"), days, fixedPay.ToString("F2"), variable.ToString("F2"), x.UnpaidLeaveDays)).Append("\r\n");
            }
            var now = LedgerLoader.DubaiNow();
            sb.Append(string.Join(",", "SCR", hs.HrEmployerMolId, hs.HrEmployerBankRouting, now.ToString("yyyy-MM-dd"), now.ToString("HHmm"), ms.ToString("MMyyyy"), lines.Count,
                R2(lines.Sum(x => x.Net)).ToString("F2"), "AED", hs.BusinessName));
            var name = $"{(hs.HrEmployerMolId == "" ? "EMPLOYER" : hs.HrEmployerMolId)}{now:yyMMddHHmmss}.SIF";
            return Results.File(Encoding.ASCII.GetBytes(sb.ToString()), "text/plain", name);
        });

        // ---------- my payslips (staff login linked to a staff file) ----------
        t.MapGet("/me/payslips", async (AppDbContext db, ITenantContext tc) =>
        {
            if (tc.StaffId is not { } sid) return Results.Ok(Array.Empty<object>());
            var rows = await (from line in db.PayrollLines.AsNoTracking()
                              join run in db.PayrollRuns.AsNoTracking() on line.RunId equals run.Id
                              where line.StaffId == sid && run.Status == "approved"
                              orderby run.Month descending
                              select new { run.Month, line }).ToListAsync();
            return Results.Ok(rows);
        }).RequireModule("payroll");
    }

    private static decimal Paid(Ledger l, Guid lineId) => R2(l.S.Expenses.Where(e => e.PayrollLineId == lineId).Sum(e => e.Amount));

    private static Expense? PaySalary(Ledger l, PayrollLine line, PayrollRun run, Guid from, DateOnly date, MoneyService money)
    {
        var paid = Paid(l, line.Id);
        var amount = R2(line.Net - paid);
        if (amount <= 0) return null;
        return money.AddExpense(new Expense
        {
            Date = date, Category = "Salaries", Amount = amount, PaidFromType = PartyType.CashBook, PaidFromId = from,
            Note = $"Salary {ParseMonth(run.Month):MMMM yyyy} · {l.PartyName(PartyType.Staff, line.StaffId)}",
            HrKind = "salary", HrStaffId = line.StaffId, PayrollLineId = line.Id, AdvanceRecovered = paid > 0 ? 0 : line.AdvanceRecovery,
        });
    }
}
