using Microsoft.EntityFrameworkCore;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Common;

/// <summary>Turns business-rule errors into 400 { error } so the web app can show them.</summary>
public sealed class ErrorMiddleware(RequestDelegate next, ILogger<ErrorMiddleware> log)
{
    public async Task Invoke(HttpContext ctx)
    {
        try { await next(ctx); }
        catch (BusinessRuleException ex)
        {
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
        }
        catch (DbUpdateConcurrencyException)
        {
            ctx.Response.StatusCode = 409;
            await ctx.Response.WriteAsJsonAsync(new { error = "Someone else changed this record. Reload and try again." });
        }
        catch (Exception ex) when (!ctx.Response.HasStarted)
        {
            log.LogError(ex, "Unhandled error");
            ctx.Response.StatusCode = 500;
            await ctx.Response.WriteAsJsonAsync(new { error = "Something went wrong. Please try again." });
        }
    }
}

/// <summary>Blocks writes when the subscription is suspended or expired (reading and exporting still work).</summary>
public sealed class ActiveTenantFilter(AppDbContext db, ITenantContext t, IConfiguration cfg) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        if (t.IsSuperAdmin || t.TenantId == Guid.Empty || HttpMethods.IsGet(ctx.HttpContext.Request.Method)) return await next(ctx);
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(x => x.Id == t.TenantId);
        if (tenant == null) return Results.Json(new { error = "Business not found." }, statusCode: 404);
        var today = DateOnly.FromDateTime(LedgerLoader.DubaiNow());
        var grace = cfg.GetValue("App:GraceDays", 7);
        string? why = tenant.Status switch
        {
            "suspended" => "This business account is suspended. Please contact ProBookz.",
            "trial" when tenant.TrialEndsOn < today => "Your free trial has ended. Please contact ProBookz to activate your plan.",
            "active" when tenant.PaidUntil < today.AddDays(-grace) => "Your subscription has expired. Please renew to keep adding data.",
            _ => null,
        };
        return why == null ? await next(ctx) : Results.Json(new { error = why }, statusCode: 402);
    }
}

public static class EndpointExtensions
{
    /// <summary>Only tenants whose plan includes <paramref name="module"/> can call these routes.</summary>
    public static TBuilder RequireModule<TBuilder>(this TBuilder b, string module) where TBuilder : IEndpointConventionBuilder =>
        b.AddEndpointFilter(async (ctx, next) =>
        {
            var t = ctx.HttpContext.RequestServices.GetRequiredService<ITenantContext>();
            if (t.IsSuperAdmin || (Plans.Modules.TryGetValue(t.Plan, out var mods) && mods.Contains(module))) return await next(ctx);
            return Results.Json(new { error = "Your plan does not include this feature. Upgrade to ProBookz Full." }, statusCode: 403);
        });

    public static TBuilder RequireRoles<TBuilder>(this TBuilder b, params string[] roles) where TBuilder : IEndpointConventionBuilder =>
        b.AddEndpointFilter(async (ctx, next) =>
        {
            var t = ctx.HttpContext.RequestServices.GetRequiredService<ITenantContext>();
            if (t.IsSuperAdmin || roles.Contains(t.Role)) return await next(ctx);
            return Results.Json(new { error = "You don't have permission for this action." }, statusCode: 403);
        });
}

public static class Db
{
    public static DateOnly Today() => DateOnly.FromDateTime(LedgerLoader.DubaiNow());

    public static async Task<TenantSettings> SettingsAsync(this AppDbContext db) =>
        await db.Settings.FirstOrDefaultAsync(s => s.TenantId == db.TenantId) ?? throw new BusinessRuleException("Settings missing for this business.");

    public static async Task<T> GetAsync<T>(this DbSet<T> set, Guid id, string what = "Record") where T : Entity =>
        await set.FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessRuleException($"{what} not found.");

    public static void Require(bool ok, string message)
    {
        if (!ok) throw new BusinessRuleException(message);
    }

    public static string NewStatus(TenantSettings s) => s.Approvals ? RecordStatus.Pending : RecordStatus.CfoApproved;

    public static Expense NewExpense(DateOnly date, string category, decimal amount, Guid paidFrom, string note) => new()
    {
        Type = ExpenseType.Expense, Date = date, Category = category, Amount = amount,
        PaidFromType = PartyType.CashBook, PaidFromId = paidFrom, Note = note,
    };
}
