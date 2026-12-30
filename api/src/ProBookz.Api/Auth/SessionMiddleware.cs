using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ProBookz.Application;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Auth;

/// <summary>
/// Who is working, in which business, with which role and plan. Empty until <see cref="SessionMiddleware"/> has checked it
/// against the database: nothing here is taken from the token alone.
/// </summary>
public sealed class RequestSession : ITenantContext
{
    public Guid TenantId => Tenant?.Id ?? Guid.Empty;
    public Guid? UserId { get; private set; }
    public string Role { get; private set; } = "";
    public string Plan => Tenant?.Plan ?? "";
    public bool IsSuperAdmin { get; private set; }
    public Guid? StaffId { get; private set; }
    /// <summary>The active business (read-only copy), for the subscription check.</summary>
    public Tenant? Tenant { get; private set; }

    internal void SetUser(Guid userId, bool isSuperAdmin) { UserId = userId; IsSuperAdmin = isSuperAdmin; }
    internal void SetBusiness(Tenant tenant, Membership m) { Tenant = tenant; Role = m.Role; StaffId = m.StaffId; }
}

/// <summary>
/// Checks the signed-in user and their membership on every request. Removing a member, changing a role or plan, or changing
/// a password therefore works immediately, not when the 15-minute token ends.
/// </summary>
public sealed class SessionMiddleware(RequestDelegate next)
{
    public async Task Invoke(HttpContext http, AppDbContext db, RequestSession session)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<IAuthorizeData>() == null || http.User.Identity?.IsAuthenticated != true) { await next(http); return; }

        Guid.TryParse(http.User.FindFirst("sub")?.Value, out var userId);
        Guid.TryParse(http.User.FindFirst("tid")?.Value, out var tenantId);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.IsSuperAdmin, u.SessionVersion }).FirstOrDefaultAsync();
        if (user == null || http.User.FindFirst("sv")?.Value != user.SessionVersion.ToString())
        {
            await Refuse(http, 401, "session_ended", "Your session has ended. Please sign in again.");
            return;
        }
        session.SetUser(userId, user.IsSuperAdmin);

        if (tenantId != Guid.Empty)
        {
            var found = await (from m in db.Memberships.AsNoTracking()
                               join t in db.Tenants.AsNoTracking() on m.TenantId equals t.Id
                               where m.UserId == userId && m.TenantId == tenantId && m.Active
                               select new { m, t }).FirstOrDefaultAsync();
            if (found != null) session.SetBusiness(found.t, found.m);
        }
        await next(http);
    }

    public static Task Refuse(HttpContext http, int status, string code, string error)
    {
        http.Response.StatusCode = status;
        return http.Response.WriteAsJsonAsync(new { error, code });
    }
}
