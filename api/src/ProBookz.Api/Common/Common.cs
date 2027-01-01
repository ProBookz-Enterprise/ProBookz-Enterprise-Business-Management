using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Auth;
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
            if (ex.Code == null) await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
            else await ctx.Response.WriteAsJsonAsync(new { error = ex.Message, code = ex.Code, value = ex.Value });
        }
        catch (BadHttpRequestException ex)
        {
            ctx.Response.StatusCode = ex.StatusCode;
            await ctx.Response.WriteAsJsonAsync(new { error = "Some of the information sent is missing or not valid. Check the form and try again." });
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

/// <summary>Needs an active membership in the chosen business. Blocks writes when the subscription is suspended or expired (reading and exporting still work).</summary>
public sealed class ActiveTenantFilter(RequestSession t, IConfiguration cfg) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        if (t.Tenant is not { } tenant)
            return Results.Json(new { error = "You don't have access to this business. Choose another one or ask its owner.", code = "no_business" }, statusCode: 403);
        // an approved settings change that starts today (or started while nobody was working)
        if (tenant.NextSettingsOn <= Db.Today()) await Features.SettingsService.ApplyDueAsync(ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>());
        if (HttpMethods.IsGet(ctx.HttpContext.Request.Method)) return await next(ctx);
        var why = WhyReadOnly(tenant, cfg);
        return why == null ? await next(ctx) : Results.Json(new { error = why, code = "read_only" }, statusCode: 402);
    }

    /// <summary>The reason this business can only read and export, or null. The web app gets the same answer in the session.</summary>
    public static string? WhyReadOnly(Tenant tenant, IConfiguration cfg)
    {
        var today = DateOnly.FromDateTime(LedgerLoader.DubaiNow());
        var grace = cfg.GetValue("App:GraceDays", 7);
        return tenant.Status switch
        {
            "suspended" => "This business account is suspended. Please contact ProBookz.",
            "trial" when tenant.TrialEndsOn < today => "Your free trial has ended. Please contact ProBookz to activate your plan.",
            "active" when tenant.PaidUntil < today.AddDays(-grace) => "Your subscription has expired. Please renew to keep adding data.",
            _ => null,
        };
    }
}

public static class EndpointExtensions
{
    // The super admin has no shortcut here: inside a business only the membership role and the plan count.

    private sealed record Needs(string? Module, string[]? Roles);

    /// <summary>What the filters below will decide, for a filter that runs before them.</summary>
    public static bool MayUse(Endpoint? endpoint, ITenantContext t) =>
        endpoint?.Metadata.GetOrderedMetadata<Needs>().All(n => (n.Module == null || Plans.Includes(t.Plan, n.Module)) && (n.Roles == null || n.Roles.Contains(t.Role))) ?? true;

    /// <summary>Only tenants whose plan includes <paramref name="module"/> can call these routes.</summary>
    public static TBuilder RequireModule<TBuilder>(this TBuilder b, string module) where TBuilder : IEndpointConventionBuilder =>
        b.WithMetadata(new Needs(module, null)).AddEndpointFilter(async (ctx, next) =>
        {
            var t = ctx.HttpContext.RequestServices.GetRequiredService<ITenantContext>();
            if (Plans.Includes(t.Plan, module)) return await next(ctx);
            return Results.Json(new { error = "Your plan does not include this feature. Upgrade to ProBookz Full." }, statusCode: 403);
        });

    public static TBuilder RequireRoles<TBuilder>(this TBuilder b, params string[] roles) where TBuilder : IEndpointConventionBuilder =>
        b.WithMetadata(new Needs(null, roles)).AddEndpointFilter(async (ctx, next) =>
        {
            var t = ctx.HttpContext.RequestServices.GetRequiredService<ITenantContext>();
            if (roles.Contains(t.Role)) return await next(ctx);
            return Results.Json(new { error = "You don't have permission for this action." }, statusCode: 403);
        });
}

public static class Db
{
    public static DateOnly Today() => DateOnly.FromDateTime(LedgerLoader.DubaiNow());

    public static async Task<TenantSettings> SettingsAsync(this AppDbContext db) =>
        await db.Settings.FirstOrDefaultAsync(s => s.TenantId == db.TenantId) ?? throw new BusinessRuleException("Settings missing for this business.");

    /// <summary>
    /// One change at a time in this business for settings, account lists and opening balances. Take it inside a transaction and before reading:
    /// then a card limit, an archive or a new account can't change between the check and the save of an opening balance (GAP-098).
    /// </summary>
    public static Task LockBusinessAsync(this AppDbContext db) => db.Database.ExecuteSqlAsync($"SELECT 1 FROM settings WHERE tenant_id = {db.TenantId} FOR UPDATE");

    public static async Task<T> GetAsync<T>(this DbSet<T> set, Guid id, string what = "Record") where T : Entity =>
        await set.FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessRuleException($"{what} not found.");

    public static void Require(bool ok, string message)
    {
        if (!ok) throw new BusinessRuleException(message);
    }

    /// <summary>The page was opened with an older version of this row, so the person decided on figures that are gone (GAP-031). Old callers send no version.</summary>
    public static void Expect(IVersioned row, uint? version)
    {
        if (version is { } v && v != row.RowVersion) throw new DbUpdateConcurrencyException();
    }

    /// <summary>
    /// A decision about somebody's entry (approve, reject, reopen, restore, delete, cancel) is refused when it does not say which version the person saw.
    /// Without this a second click, or a list from an hour ago, would decide about figures that nobody looked at (GAP-012, GAP-014).
    /// </summary>
    public static uint Seen(uint? version) =>
        version ?? throw new BusinessRuleException("The request does not say which version was on the screen. Reload the page, look at it again and then decide.", "version_missing");

    public static string NewStatus(TenantSettings s) => s.Approvals ? RecordStatus.Pending : RecordStatus.CfoApproved;

    /// <summary>A reason that somebody can read later.</summary>
    public static string Reason(string? text, string ask = "Enter a reason.")
    {
        var s = text?.Trim() ?? "";
        Require(s.Length is >= 3 and <= 300, ask);
        return s;
    }

    /// <summary>
    /// While the business uses approvals: an entry with the final approval is locked for everybody until the owner or CFO reopens it; after the first
    /// approval only a manager, the owner or the CFO changes it, and that cancels the approval (GAP-012, <see cref="ApprovalRules"/>).
    /// </summary>
    public static bool MayChange(Record r, TenantSettings s, ITenantContext t) => !s.Approvals || r.Status switch
    {
        RecordStatus.CfoApproved => false,
        RecordStatus.ManagerApproved => Roles.Managers.Contains(t.Role),
        _ => true,
    };

    public static void RequireMayChange(Record r, TenantSettings s, ITenantContext t) =>
        Require(MayChange(r, s, t), r.Status == RecordStatus.CfoApproved
            ? ApprovalRules.Locked(r.TxnNo)
            : $"{r.TxnNo} is approved by a manager. Only a manager, the owner or the CFO can change it.");

    public static Expense NewExpense(DateOnly date, string category, decimal amount, Guid paidFrom, string note) => new()
    {
        Type = ExpenseType.Expense, Date = date, Category = category, Amount = amount,
        PaidFromType = PartyType.CashBook, PaidFromId = paidFrom, Note = note,
    };
}
