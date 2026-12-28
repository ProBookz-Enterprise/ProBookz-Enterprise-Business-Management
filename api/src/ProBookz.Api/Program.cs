using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Auth;
using ProBookz.Api.Common;
using ProBookz.Api.Features;
using ProBookz.Application;
using ProBookz.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
builder.Services.AddDbContext<AppDbContext>(o => o
    .UseNpgsql(cfg.GetConnectionString("Default"))
    .UseSnakeCaseNamingConvention());
builder.Services.AddScoped<NumberService>();
builder.Services.AddScoped<LedgerLoader>();
builder.Services.AddScoped<InvoiceService>();
builder.Services.AddScoped<MoneyService>();
builder.Services.AddSingleton<TokenService>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = TokenService.ValidationParameters(cfg);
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
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/health", () => Results.Ok(new { ok = true }));

var api = app.MapGroup("/api/v1");
api.MapAuthEndpoints();

// everything below needs a signed-in user working in an active business
var t = api.MapGroup("").RequireAuthorization().AddEndpointFilter<ActiveTenantFilter>();
t.MapAdminEndpoints();
t.MapSettingsEndpoints();
t.MapListEndpoints();
t.MapSalesEndpoints();
t.MapMoneyEndpoints();
t.MapReportEndpoints();
t.MapOfficeEndpoints();
t.MapHrEndpoints();
t.MapDataEndpoints();
t.MapFileEndpoints();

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

app.Run();

public partial class Program;
