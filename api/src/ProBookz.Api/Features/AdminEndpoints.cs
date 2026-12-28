using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Auth;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <summary>Super admin (manual billing / activation) and each business's own users &amp; invitations.</summary>
public static class AdminEndpoints
{
    public sealed record TenantUpdate(string Plan, string Status, DateOnly? TrialEndsOn, DateOnly? PaidUntil, string? AdminNote);
    public sealed record InviteInput(string Email, string Role, Guid? StaffId);
    public sealed record MemberUpdate(string Role, Guid? StaffId, bool Active);
    public sealed record ResetLinkInput(string Email);

    public static void MapAdminEndpoints(this RouteGroupBuilder t)
    {
        // ---------- super admin: all businesses ----------
        var sa = t.MapGroup("/admin").WithTags("Super admin").AddEndpointFilter(async (ctx, next) =>
            ctx.HttpContext.RequestServices.GetRequiredService<ITenantContext>().IsSuperAdmin ? await next(ctx) : Results.Json(new { error = "Super admin only." }, statusCode: 403));

        sa.MapGet("/tenants", async (AppDbContext db) =>
            await (from tn in db.Tenants.AsNoTracking()
                   let owner = (from m in db.Memberships join u in db.Users on m.UserId equals u.Id where m.TenantId == tn.Id && m.Role == Roles.Owner select u.Email).FirstOrDefault()
                   orderby tn.CreatedAt descending
                   select new
                   {
                       tn.Id, tn.Name, tn.Plan, tn.Status, tn.TrialEndsOn, tn.PaidUntil, tn.Country, tn.AdminNote, tn.CreatedAt, owner,
                       users = db.Memberships.Count(m => m.TenantId == tn.Id && m.Active),
                       records = db.Records.IgnoreQueryFilters().Count(r => r.TenantId == tn.Id && r.DeletedAt == null),
                       lastActivity = db.Records.IgnoreQueryFilters().Where(r => r.TenantId == tn.Id).Max(r => (DateTimeOffset?)r.SubmitDate),
                   }).ToListAsync());

        sa.MapPut("/tenants/{id:guid}", async (Guid id, TenantUpdate u, AppDbContext db) =>
        {
            var tn = await db.Tenants.FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessRuleException("Business not found.");
            Db.Require(Plans.Modules.ContainsKey(u.Plan), "Unknown plan.");
            Db.Require(u.Status is "trial" or "active" or "suspended", "Unknown status.");
            tn.Plan = u.Plan; tn.Status = u.Status; tn.TrialEndsOn = u.TrialEndsOn; tn.PaidUntil = u.PaidUntil; tn.AdminNote = u.AdminNote ?? "";
            await db.SaveChangesAsync();
            return Results.Ok(tn);
        });

        // ProBookz support: reset link for any user (send it to them by WhatsApp)
        sa.MapPost("/users/reset-link", async (ResetLinkInput input, AppDbContext db, ITenantContext tc, IConfiguration cfg) =>
        {
            var email = input.Email.Trim().ToLowerInvariant();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email) ?? throw new BusinessRuleException("No user with this email.");
            return Results.Ok(new { link = await AuthEndpoints.CreateResetLinkAsync(db, cfg, user.Id, tc.UserId ?? Guid.Empty), expiresInHours = 24 });
        });

        sa.MapGet("/stats", async (AppDbContext db) =>
        {
            var today = Db.Today();
            return new
            {
                businesses = await db.Tenants.CountAsync(),
                active = await db.Tenants.CountAsync(x => x.Status == "active" && (x.PaidUntil == null || x.PaidUntil >= today)),
                trial = await db.Tenants.CountAsync(x => x.Status == "trial" && x.TrialEndsOn >= today),
                expired = await db.Tenants.CountAsync(x => (x.Status == "trial" && x.TrialEndsOn < today) || (x.Status == "active" && x.PaidUntil < today)),
                suspended = await db.Tenants.CountAsync(x => x.Status == "suspended"),
                users = await db.Users.CountAsync(),
                basic = await db.Tenants.CountAsync(x => x.Plan == Plans.Basic),
                full = await db.Tenants.CountAsync(x => x.Plan == Plans.Full),
            };
        });

        // ---------- this business: team ----------
        var team = t.MapGroup("/team").WithTags("Team");

        team.MapGet("", async (AppDbContext db, ITenantContext tc) => new
        {
            members = await (from m in db.Memberships.AsNoTracking()
                             join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                             where m.TenantId == tc.TenantId
                             orderby u.Name
                             select new { m.Id, m.UserId, u.Name, u.Email, m.Role, m.StaffId, m.Active, u.LastLoginAt }).ToListAsync(),
            invitations = await db.Invitations.AsNoTracking().Where(i => i.TenantId == tc.TenantId && i.AcceptedAt == null && i.ExpiresAt > DateTimeOffset.UtcNow)
                .Select(i => new { i.Id, i.Email, i.Role, i.ExpiresAt }).ToListAsync(),
        }).RequireRoles(Roles.Managers);

        // Creates an invitation and returns the link. The team sends it (email sending can be added with Azure Communication Services).
        team.MapPost("/invitations", async (InviteInput input, AppDbContext db, ITenantContext tc, IConfiguration cfg) =>
        {
            var email = input.Email.Trim().ToLowerInvariant();
            Db.Require(email.Contains('@'), "Enter a valid email.");
            Db.Require(Roles.All.Contains(input.Role), "Unknown role.");
            Db.Require(input.Role != Roles.Owner || tc.Role == Roles.Owner || tc.IsSuperAdmin, "Only the owner can invite another owner.");
            var already = await (from m in db.Memberships join u in db.Users on m.UserId equals u.Id where m.TenantId == tc.TenantId && u.Email == email && m.Active select m).AnyAsync();
            Db.Require(!already, "This person is already in your team.");
            var raw = TokenService.NewSecret();
            db.Invitations.Add(new Invitation
            {
                TenantId = tc.TenantId, Email = email, Role = input.Role, StaffId = input.StaffId, TokenHash = TokenService.Hash(raw),
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(7), InvitedBy = tc.UserId ?? Guid.Empty,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { link = $"{cfg["App:WebUrl"]}/#/invite/{raw}", expiresInDays = 7 });
        }).RequireRoles(Roles.Managers);

        team.MapDelete("/invitations/{id:guid}", async (Guid id, AppDbContext db, ITenantContext tc) =>
        {
            var inv = await db.Invitations.FirstOrDefaultAsync(i => i.Id == id && i.TenantId == tc.TenantId);
            if (inv == null) return Results.NotFound();
            db.Invitations.Remove(inv);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRoles(Roles.Managers);

        team.MapPut("/members/{id:guid}", async (Guid id, MemberUpdate u, AppDbContext db, ITenantContext tc) =>
        {
            var m = await db.Memberships.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tc.TenantId) ?? throw new BusinessRuleException("Member not found.");
            Db.Require(Roles.All.Contains(u.Role), "Unknown role.");
            Db.Require(m.UserId != tc.UserId || (u.Role == m.Role && u.Active), "You can't change your own role or remove yourself.");
            Db.Require((m.Role != Roles.Owner && u.Role != Roles.Owner) || tc.Role == Roles.Owner || tc.IsSuperAdmin, "Only the owner can change an owner.");
            if (m.Role == Roles.Owner && (u.Role != Roles.Owner || !u.Active))
                Db.Require(await db.Memberships.CountAsync(x => x.TenantId == tc.TenantId && x.Role == Roles.Owner && x.Active && x.Id != id) > 0, "A business needs at least one owner.");
            m.Role = u.Role; m.StaffId = u.StaffId; m.Active = u.Active;
            foreach (var rt in await db.RefreshTokens.Where(r => r.UserId == m.UserId && r.TenantId == tc.TenantId && r.RevokedAt == null).ToListAsync())
                rt.RevokedAt = DateTimeOffset.UtcNow; // forces a fresh token with the new role
            await db.SaveChangesAsync();
            return Results.Ok(m);
        }).RequireRoles(Roles.Managers);

        // Owner makes a reset link for a team member who forgot their password.
        // Not allowed for people who also work in another business (that would let one owner take over another business's login) — ProBookz support does those.
        team.MapPost("/members/{id:guid}/reset-link", async (Guid id, AppDbContext db, ITenantContext tc, IConfiguration cfg) =>
        {
            var m = await db.Memberships.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tc.TenantId) ?? throw new BusinessRuleException("Member not found.");
            Db.Require(m.UserId != tc.UserId, "To change your own password use My account → Change password.");
            var user = await db.Users.FirstAsync(u => u.Id == m.UserId);
            Db.Require(!user.IsSuperAdmin, "Not allowed for this account.");
            Db.Require(!await db.Memberships.AnyAsync(x => x.UserId == m.UserId && x.TenantId != tc.TenantId), "This person also works in another business. Ask ProBookz support to reset their password.");
            return Results.Ok(new { link = await AuthEndpoints.CreateResetLinkAsync(db, cfg, user.Id, tc.UserId ?? Guid.Empty), expiresInHours = 24 });
        }).RequireRoles(Roles.Owner);

        team.MapGet("/audit", async (Guid? entityId, int? take, AppDbContext db) =>
            await (from a in db.AuditLogs.AsNoTracking()
                   join u in db.Users.AsNoTracking() on a.UserId equals (Guid?)u.Id into uj
                   from u in uj.DefaultIfEmpty()
                   where entityId == null || a.EntityId == entityId
                   orderby a.CreatedAt descending
                   select new { a.Id, a.CreatedAt, a.Action, a.EntityType, a.EntityId, a.Changes, user = u == null ? null : u.Name })
                .Take(Math.Clamp(take ?? 200, 1, 1000)).ToListAsync()).RequireRoles([Roles.Owner, Roles.Cfo]);
    }
}
