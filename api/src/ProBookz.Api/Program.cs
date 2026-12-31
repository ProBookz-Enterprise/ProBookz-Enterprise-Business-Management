using System.Globalization;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Auth;
using ProBookz.Api.Common;
using ProBookz.Api.Features;
using ProBookz.Application;
using ProBookz.Infrastructure;

// Alert texts and CSV files must look the same on every server, whatever the computer's language is.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
if (string.IsNullOrWhiteSpace(cfg.GetConnectionString("Default"))) throw new InvalidOperationException("ConnectionStrings:Default is missing. Set it with user-secrets or an environment variable (README, section 2).");
if (Encoding.UTF8.GetByteCount(cfg["Jwt:Key"] ?? "") < 32) throw new InvalidOperationException("Jwt:Key is missing or too short. Use at least 64 random characters (README, section 2).");

builder.Services.AddScoped<RequestSession>();
builder.Services.AddScoped<ITenantContext>(s => s.GetRequiredService<RequestSession>());
builder.Services.AddDbContext<AppDbContext>(o => o
    .UseNpgsql(cfg.GetConnectionString("Default"))
    .UseSnakeCaseNamingConvention());
builder.Services.AddScoped<NumberService>();
builder.Services.AddScoped<LedgerLoader>();
builder.Services.AddScoped<InvoiceService>();
builder.Services.AddScoped<MoneyService>();
builder.Services.AddScoped<CreditService>();
builder.Services.AddScoped<BulkService>();
builder.Services.AddScoped<ReviewService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<RuleService>();
builder.Services.AddScoped<OpeningService>();
builder.Services.AddSingleton<TokenService>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = TokenService.ValidationParameters(cfg);
    o.Events = new JwtBearerEvents
    {
        OnChallenge = async ctx =>
        {
            ctx.HandleResponse();
            await SessionMiddleware.Refuse(ctx.HttpContext, 401, "not_signed_in", "Please sign in.");
        },
    };
});
builder.Services.AddAuthorization();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(cfg.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"])
    .AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
// Brute-force protection for sign-in, sign-up, invites and password reset: 10 tries per minute per IP.
// Behind Azure App Service set ASPNETCORE_FORWARDEDHEADERS_ENABLED=true so the real client IP is used.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (ctx, ct) =>
    {
        ctx.HttpContext.Response.ContentType = "application/json";
        await ctx.HttpContext.Response.WriteAsync("{\"error\":\"Too many attempts. Please wait a minute and try again.\"}", ct);
    };
    o.AddPolicy(AuthEndpoints.RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = cfg.GetValue("App:AuthAttemptsPerMinute", 10), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

var app = builder.Build();

app.UseMiddleware<ErrorMiddleware>();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<SessionMiddleware>();
app.Use(SaveOnceFilter.HashBody);
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapHealthEndpoints();

var api = app.MapGroup("/api/v1");
api.MapAuthEndpoints();
api.MapPlatformEndpoints(); // super admin only

// everything below needs a signed-in user who is an active member of the chosen business
var t = api.MapGroup("").RequireAuthorization().AddEndpointFilter<ActiveTenantFilter>();
t.MapTeamEndpoints();
t.MapSettingsEndpoints();
t.MapListEndpoints();
t.MapRuleEndpoints();
t.MapOpeningEndpoints();
t.MapSalesEndpoints();
t.MapMoneyEndpoints();
t.MapReportEndpoints();
t.MapOfficeEndpoints();
t.MapHrEndpoints();
t.MapDataEndpoints();
t.MapFileEndpoints();
t.MapSearchEndpoints();

if (args.Contains("--migrate"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

// One-time setup:  PROBOOKZ_ADMIN_PASSWORD=... dotnet run -- --create-super-admin you@company.com "Your Name"
var saIndex = Array.IndexOf(args, "--create-super-admin");
if (saIndex >= 0)
{
    await SuperAdminSetup.RunAsync(app.Services, args.ElementAtOrDefault(saIndex + 1), args.ElementAtOrDefault(saIndex + 2));
    return;
}

using (var scope = app.Services.CreateScope())
{
    var health = await Health.CheckAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), app.Environment, app.Logger);
    if (health.RowSecurity.StartsWith("bypassed")) app.Logger.LogWarning("The database login is a superuser or has BYPASSRLS, so row-level security is off. Use a normal login (README, section 2).");
    else if (!health.Ready) app.Logger.LogWarning("Not ready: database {Database}, schema {Schema}", health.Database, health.Schema);
}

app.Run();

public partial class Program;
