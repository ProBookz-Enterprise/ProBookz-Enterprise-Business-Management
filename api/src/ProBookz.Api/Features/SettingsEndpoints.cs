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

        t.MapPut("/settings", async (TenantSettings body, SettingsService svc) => Results.Ok(await svc.SaveAsync(body))).RequireRoles(Roles.Managers).WithTags("Settings");

        var g = t.MapGroup("/settings/revisions").RequireRoles(Roles.Managers).WithTags("Settings");
        g.MapGet("", async (SettingsService svc) => Results.Ok(await svc.HistoryAsync()));
        g.MapPost("", async (ProposeInput input, SettingsService svc) => Results.Ok(await svc.ProposeAsync(input)));
        g.MapPost("{id:guid}/{decision:regex(^(approve|reject|cancel)$)}", async (Guid id, string decision, DecisionInput? input, SettingsService svc) =>
            Results.Ok(await svc.DecideAsync(id, decision, input?.Note, input?.AcceptVersion))).RequireRoles(Roles.Approvers);

        // one call that loads every list the screens need for dropdowns
        t.MapGet("/lookups", async (AppDbContext db) => new
        {
            customers = await db.Customers.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Phone, x.Tier, x.VatApplicable, x.OnHold, x.GroupId, archived = x.ArchivedAt != null }).ToListAsync(),
            agents = await db.Agents.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.CommissionSettlement, archived = x.ArchivedAt != null }).ToListAsync(),
            cashBooks = await db.CashBooks.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Type, x.IsCustomerCard, x.IsServiceAgentCard, archived = x.ArchivedAt != null }).ToListAsync(),
            staff = await db.Staff.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Status, x.DepartmentId }).ToListAsync(),
            owners = await db.Owners.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, archived = x.ArchivedAt != null }).ToListAsync(),
            departments = await db.Departments.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync(),
            packages = await db.Packages.AsNoTracking().OrderBy(x => x.Name).ToListAsync(),
            companies = await db.Companies.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.CustomerId, archived = x.ArchivedAt != null }).ToListAsync(),
            customerGroups = await db.CustomerGroups.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync(),
            representatives = await db.Representatives.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.IsPro, x.IsReferrer, x.CompanyIds, x.CustomerIds, archived = x.ArchivedAt != null }).ToListAsync(),
            services = await db.ServiceItems.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Category, x.Aliases, archived = x.ArchivedAt != null }).ToListAsync(),
            settings = await db.SettingsAsync(),
        }).WithTags("Settings");
    }
}
