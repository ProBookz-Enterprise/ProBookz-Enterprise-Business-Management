using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

public static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this RouteGroupBuilder t)
    {
        t.MapGet("/settings", async (AppDbContext db) => await db.SettingsAsync()).WithTags("Settings");

        t.MapPut("/settings", async (TenantSettings body, AppDbContext db, ITenantContext tc) =>
        {
            var s = await db.SettingsAsync();
            Db.Require(body.VatRate is >= 0 and <= 100, "VAT rate must be between 0 and 100.");
            Db.Require(body.VatQuarterEndMonth is >= 1 and <= 12, "Choose the month a VAT quarter ends.");
            Db.Require(body.BusinessName.Trim() != "", "Enter the business name.");
            Db.Require(body.Prefixes.Values.All(p => p.Length <= 10), "Number prefixes can be up to 10 characters.");
            // without this rule a manager could switch approvals off, change an approved entry and switch them on again (GAP-012)
            Db.Require(body.Approvals == s.Approvals || Roles.Approvers.Contains(tc.Role), "Only the owner or CFO can switch approvals on or off.");
            var tenantId = s.TenantId;
            foreach (var p in typeof(TenantSettings).GetProperties().Where(p => p.CanWrite && p.Name != nameof(TenantSettings.TenantId)))
                p.SetValue(s, p.GetValue(body));
            s.TenantId = tenantId;
            s.ServiceTypes = Clean(s.ServiceTypes); s.ExpenseCategories = Clean(s.ExpenseCategories);
            s.CompanyDocTypes = Clean(s.CompanyDocTypes); s.EmployeeDocTypes = Clean(s.EmployeeDocTypes);
            s.TrackerDocTypes = Clean(s.TrackerDocTypes); s.TrackerHolderTypes = Clean(s.TrackerHolderTypes);
            // keep the business name on the tenant (super admin list) in step
            if (await db.Tenants.FirstOrDefaultAsync(x => x.Id == tc.TenantId) is { } tn) tn.Name = s.BusinessName.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(s);
        }).RequireRoles([Roles.Owner, Roles.Manager, Roles.Cfo]).WithTags("Settings");

        // one call that loads every list the screens need for dropdowns
        t.MapGet("/lookups", async (AppDbContext db) => new
        {
            customers = await db.Customers.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Phone, x.Tier, x.VatApplicable, x.OnHold }).ToListAsync(),
            agents = await db.Agents.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.CommissionSettlement }).ToListAsync(),
            cashBooks = await db.CashBooks.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Type, x.IsCustomerCard, x.IsServiceAgentCard }).ToListAsync(),
            staff = await db.Staff.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Status, x.DepartmentId }).ToListAsync(),
            owners = await db.Owners.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync(),
            departments = await db.Departments.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync(),
            packages = await db.Packages.AsNoTracking().OrderBy(x => x.Name).ToListAsync(),
            companies = await db.Companies.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.CustomerId }).ToListAsync(),
            settings = await db.SettingsAsync(),
        }).WithTags("Settings");
    }

    private static List<string> Clean(List<string> list) =>
        list.Select(x => x.Trim()).Where(x => x != "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
