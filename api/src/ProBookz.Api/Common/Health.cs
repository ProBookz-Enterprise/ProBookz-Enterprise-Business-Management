using Microsoft.EntityFrameworkCore;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Common;

/// <summary>
/// /health says that the API process runs. /health/ready says that it can work: database reachable, schema up to date and
/// row-level security active for the database login in use. It never returns connection details.
/// </summary>
public static class Health
{
    public sealed record Report(bool Ready, string Database, string Schema, string RowSecurity);

    public static void MapHealthEndpoints(this WebApplication app)
    {
        app.MapGet("/health", () => Results.Ok(new { ok = true }));
        app.MapGet("/health/ready", async (AppDbContext db, IHostEnvironment env, ILogger<AppDbContext> log, CancellationToken ct) =>
        {
            var r = await CheckAsync(db, env, log, ct);
            return Results.Json(r, statusCode: r.Ready ? 200 : 503);
        });
    }

    public static async Task<Report> CheckAsync(AppDbContext db, IHostEnvironment env, ILogger log, CancellationToken ct = default)
    {
        try
        {
            if ((await db.Database.GetPendingMigrationsAsync(ct)).Any()) return new(false, "ok", "migration needed", "unknown");
            // a superuser or BYPASSRLS login skips every policy, so the second guard would be off
            var bypass = await db.Database.SqlQueryRaw<bool>("SELECT (rolsuper OR rolbypassrls) AS \"Value\" FROM pg_roles WHERE rolname = current_user").SingleAsync(ct);
            return new(!bypass || env.IsDevelopment(), "ok", "ok", bypass ? "bypassed by this database login" : "active");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Readiness check failed");
            return new(false, "not reachable", "unknown", "unknown");
        }
    }
}
