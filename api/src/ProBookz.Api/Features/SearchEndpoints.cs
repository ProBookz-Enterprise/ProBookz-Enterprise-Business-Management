using Microsoft.EntityFrameworkCore;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <summary>Global search (Ctrl+K). It looks only in records the user can open: same business, same plan and role rules as the screens.</summary>
public static class SearchEndpoints
{
    public sealed record Hit(string Group, string Title, string Detail, string Link);
    private const int PerGroup = 6;

    public static void MapSearchEndpoints(this RouteGroupBuilder t) => t.MapGet("/search", async (string? q, AppDbContext db, ITenantContext tc, CancellationToken ct) =>
    {
        var text = (q ?? "").Trim();
        if (text.Length is < 2 or > 80) return Results.Ok(Array.Empty<Hit>());
        // % and _ are normal characters here, not wildcards ("\\" is the escape character)
        var like = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        bool may(string module, string[] roles) => Plans.Includes(tc.Plan, module) && roles.Contains(tc.Role);
        var hits = new List<Hit>();

        if (may("customers", Roles.Office) && Plans.Includes(tc.Plan, "reports"))
            hits.AddRange(await db.Customers.AsNoTracking().Where(c => EF.Functions.ILike(c.Name, like, "\\") || EF.Functions.ILike(c.Phone, like, "\\"))
                .OrderBy(c => c.Name).Take(PerGroup).Select(c => new Hit("customer", c.Name, c.Phone, "/customers/" + c.Id)).ToListAsync(ct));
        if (may("sales", Roles.Office))
            hits.AddRange(await db.Invoices.AsNoTracking()
                .Where(i => EF.Functions.ILike(i.No, like, "\\") || EF.Functions.ILike(i.WalkIn, like, "\\") || db.Customers.Any(c => c.Id == i.CustomerId && EF.Functions.ILike(c.Name, like, "\\")))
                .OrderByDescending(i => i.Date).ThenByDescending(i => i.No).Take(PerGroup)
                .Select(i => new Hit(i.Kind, i.No, db.Customers.Where(c => c.Id == i.CustomerId).Select(c => c.Name).FirstOrDefault() ?? i.WalkIn, "/invoices/" + i.Id)).ToListAsync(ct));
        if (may("daily", Roles.All))
            hits.AddRange((await db.Records.AsNoTracking().Where(r => r.InvoiceId != null && r.Status != RecordStatus.Rejected && r.ApplicationNo != "" && EF.Functions.ILike(r.ApplicationNo, like, "\\"))
                .OrderByDescending(r => r.Date).Take(PerGroup).Select(r => new { r.Application, r.ApplicationNo }).ToListAsync(ct))
                .Select(r => new Hit("work", r.Application, r.ApplicationNo, "/work?show=all&q=" + Uri.EscapeDataString(r.ApplicationNo))));
        if (may("documents", Roles.All))
        {
            hits.AddRange((await db.Companies.AsNoTracking().Where(c => EF.Functions.ILike(c.Name, like, "\\")).OrderBy(c => c.Name).Take(PerGroup).Select(c => new { c.Id, c.Name }).ToListAsync(ct))
                .Select(c => new Hit("company", c.Name, "", "/companies?id=" + c.Id)));
            hits.AddRange((await db.CompanyEmployees.AsNoTracking().Where(e => EF.Functions.ILike(e.Name, like, "\\")).OrderBy(e => e.Name).Take(PerGroup)
                .Select(e => new { e.Id, e.Name, Company = db.Companies.Where(c => c.Id == e.CompanyId).Select(c => c.Name).FirstOrDefault() ?? "" }).ToListAsync(ct))
                .Select(e => new Hit("employee", e.Name, e.Company, "/employees?id=" + e.Id)));
        }
        return Results.Ok(hits);
    }).WithTags("Search");
}
