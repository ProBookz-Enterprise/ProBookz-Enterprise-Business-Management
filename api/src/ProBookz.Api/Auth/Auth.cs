using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Auth;

public sealed class TokenService(IConfiguration cfg)
{
    /// <summary>
    /// The token says who signed in and which business they chose. Role, plan and access are not in it:
    /// <see cref="SessionMiddleware"/> reads them from the database on each request, so a change works at once.
    /// </summary>
    public string AccessToken(User u, Tenant? t)
    {
        var claims = new Dictionary<string, object> { ["sub"] = u.Id.ToString(), ["sv"] = u.SessionVersion.ToString() };
        if (t != null) claims["tid"] = t.Id.ToString();
        var desc = new SecurityTokenDescriptor
        {
            Issuer = cfg["Jwt:Issuer"], Audience = cfg["Jwt:Audience"], Claims = claims,
            Expires = DateTime.UtcNow.AddMinutes(cfg.GetValue("Jwt:AccessMinutes", 15)),
            SigningCredentials = new SigningCredentials(Key(cfg), SecurityAlgorithms.HmacSha256),
        };
        return new JsonWebTokenHandler().CreateToken(desc);
    }

    internal static SymmetricSecurityKey Key(IConfiguration cfg) => new(Encoding.UTF8.GetBytes(cfg["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key missing")));

    public static TokenValidationParameters ValidationParameters(IConfiguration cfg) => new()
    {
        ValidIssuer = cfg["Jwt:Issuer"], ValidAudience = cfg["Jwt:Audience"], IssuerSigningKey = Key(cfg),
        ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(1),
    };

    public static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

public sealed record RegisterRequest(string BusinessName, string Name, string Email, string Password);
public sealed record LoginRequest(string Email, string Password, Guid? TenantId);
public sealed record SwitchRequest(Guid TenantId);
public sealed record RefreshRequest(Guid? TenantId);
public sealed record AcceptInviteRequest(string Token, string Name, string Password);
public sealed record ResetPasswordRequest(string Token, string Password);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public static class AuthEndpoints
{
    private const string RefreshCookie = "pb_rt";
    public const string RateLimitPolicy = "auth";
    public const int MinPassword = 8;
    private static readonly PasswordHasher<User> Hasher = new();

    public static void MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/auth");
        // sign-in style endpoints are limited per IP (see AddRateLimiter in Program.cs); refresh/logout/me are not
        var limited = g.MapGroup("").RequireRateLimiting(RateLimitPolicy);

        limited.MapPost("/register", async (RegisterRequest r, AppDbContext db, TokenService tokens, IConfiguration cfg, HttpContext http) =>
        {
            Db.Require(r.BusinessName != null && r.Name != null && r.Email != null && r.Password != null, "Fill in all the fields.");
            var email = r.Email!.Trim().ToLowerInvariant();
            Db.Require(r.BusinessName!.Trim() != "" && r.Name!.Trim() != "", "Enter your business name and your name.");
            Db.Require(email.Contains('@'), "Enter a valid email.");
            Db.Require(r.Password!.Length >= MinPassword, $"Password must be at least {MinPassword} characters.");
            Db.Require(!await db.Users.AnyAsync(u => u.Email == email), "An account with this email already exists. Sign in instead.");

            var user = new User { Email = email, Name = r.Name!.Trim() };
            user.PasswordHash = Hasher.HashPassword(user, r.Password!);
            var tenant = new Tenant { Name = r.BusinessName.Trim(), Status = "trial", TrialEndsOn = Db.Today().AddDays(cfg.GetValue("App:TrialDays", 14)) };
            var m = new Membership { UserId = user.Id, TenantId = tenant.Id, Role = Roles.Owner };
            await db.ActAsTenantAsync(tenant.Id);
            db.AddRange(user, tenant, m, new TenantSettings { TenantId = tenant.Id, BusinessName = tenant.Name, Email = email });
            db.CashBooks.Add(new CashBook { TenantId = tenant.Id, Name = "Cash", Type = CashBookType.Debit });
            db.AddAudit("created", nameof(Tenant), tenant.Id, new { tenant.Name, tenant.Plan, tenant.Status, tenant.TrialEndsOn }, user.Id);
            await db.SaveChangesAsync();
            return await Issue(db, tokens, cfg, http, user, tenant);
        });

        limited.MapPost("/login", async (LoginRequest r, AppDbContext db, TokenService tokens, IConfiguration cfg, HttpContext http) =>
        {
            var email = (r.Email ?? "").Trim().ToLowerInvariant();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email);
            if (user == null || r.Password == null || Hasher.VerifyHashedPassword(user, user.PasswordHash, r.Password) == PasswordVerificationResult.Failed)
                return Results.Json(new { error = "Wrong email or password." }, statusCode: 401);
            user.LastLoginAt = DateTimeOffset.UtcNow;
            var tenant = await PickTenant(db, user.Id, r.TenantId);
            await db.SaveChangesAsync();
            return await Issue(db, tokens, cfg, http, user, tenant);
        });

        // The browser tab says which business it is showing, so a second tab that switched business can't move this one.
        // If that business is no longer allowed, no business is chosen: the user picks one on screen.
        g.MapPost("/refresh", async (RefreshRequest? r, AppDbContext db, TokenService tokens, IConfiguration cfg, HttpContext http) =>
        {
            if (!http.Request.Cookies.TryGetValue(RefreshCookie, out var raw)) return Results.Unauthorized();
            var hash = TokenService.Hash(raw);
            var rt = await db.RefreshTokens.FirstOrDefaultAsync(x => x.TokenHash == hash);
            if (rt == null || rt.RevokedAt != null || rt.ExpiresAt < DateTimeOffset.UtcNow) return Results.Unauthorized();
            rt.RevokedAt = DateTimeOffset.UtcNow;
            var user = await db.Users.FirstAsync(u => u.Id == rt.UserId);
            var wanted = r?.TenantId ?? rt.TenantId;
            return await Issue(db, tokens, cfg, http, user, await PickTenant(db, user.Id, wanted == Guid.Empty ? null : wanted));
        });

        g.MapPost("/switch", async (SwitchRequest r, AppDbContext db, TokenService tokens, IConfiguration cfg, HttpContext http, ITenantContext t) =>
        {
            if (t.UserId is not { } uid) return Results.Unauthorized();
            var user = await db.Users.FirstAsync(u => u.Id == uid);
            var tenant = await PickTenant(db, uid, r.TenantId);
            if (tenant == null) return Results.Json(new { error = "You are not a member of that business." }, statusCode: 403);
            return await Issue(db, tokens, cfg, http, user, tenant);
        }).RequireAuthorization();

        g.MapPost("/logout", async (AppDbContext db, HttpContext http) =>
        {
            if (http.Request.Cookies.TryGetValue(RefreshCookie, out var raw))
            {
                var hash = TokenService.Hash(raw);
                var rt = await db.RefreshTokens.FirstOrDefaultAsync(x => x.TokenHash == hash);
                if (rt != null) { rt.RevokedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(); }
            }
            http.Response.Cookies.Delete(RefreshCookie);
            return Results.Ok();
        });

        limited.MapGet("/invite/{token}", async (string token, AppDbContext db) =>
        {
            var hash = TokenService.Hash(token);
            var inv = await db.Invitations.FirstOrDefaultAsync(i => i.TokenHash == hash && i.AcceptedAt == null && i.ExpiresAt > DateTimeOffset.UtcNow);
            if (inv == null) return Results.NotFound(new { error = "This invitation is invalid or has expired." });
            var tenant = await db.Tenants.FirstAsync(x => x.Id == inv.TenantId);
            return Results.Ok(new { inv.Email, inv.Role, business = tenant.Name, hasAccount = await db.Users.AnyAsync(u => u.Email == inv.Email) });
        });

        limited.MapPost("/accept-invite", async (AcceptInviteRequest r, AppDbContext db, TokenService tokens, IConfiguration cfg, HttpContext http) =>
        {
            var hash = TokenService.Hash(r.Token);
            var inv = await db.Invitations.FirstOrDefaultAsync(i => i.TokenHash == hash && i.AcceptedAt == null && i.ExpiresAt > DateTimeOffset.UtcNow);
            if (inv == null) return Results.BadRequest(new { error = "This invitation is invalid or has expired." });
            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == inv.Email);
            if (user == null)
            {
                Db.Require(r.Password?.Length >= MinPassword, $"Password must be at least {MinPassword} characters.");
                user = new User { Email = inv.Email, Name = string.IsNullOrWhiteSpace(r.Name) ? inv.Email : r.Name.Trim() };
                user.PasswordHash = Hasher.HashPassword(user, r.Password!);
                db.Users.Add(user);
            }
            else if (Hasher.VerifyHashedPassword(user, user.PasswordHash, r.Password ?? "") == PasswordVerificationResult.Failed)
                return Results.Json(new { error = "Wrong password for your existing account." }, statusCode: 401);
            var m = await db.Memberships.FirstOrDefaultAsync(x => x.UserId == user.Id && x.TenantId == inv.TenantId);
            if (m == null) { m = new Membership { UserId = user.Id, TenantId = inv.TenantId, Role = inv.Role, StaffId = inv.StaffId }; db.Memberships.Add(m); }
            else { m.Active = true; m.Role = inv.Role; m.StaffId = inv.StaffId ?? m.StaffId; }
            inv.AcceptedAt = DateTimeOffset.UtcNow;
            await db.ActAsTenantAsync(inv.TenantId);
            db.AddAudit("joined", nameof(Membership), m.Id, new { user.Email, m.Role, m.StaffId }, user.Id);
            await db.SaveChangesAsync();
            var tenant = await db.Tenants.FirstAsync(x => x.Id == inv.TenantId);
            return await Issue(db, tokens, cfg, http, user, tenant);
        });

        // ---------- password reset (link made by the owner or ProBookz support; no email service yet) ----------
        limited.MapGet("/reset/{token}", async (string token, AppDbContext db) =>
        {
            var pr = await FindResetAsync(db, token);
            if (pr == null) return Results.NotFound(new { error = "This reset link is invalid, used or expired. Ask for a new one." });
            var user = await db.Users.FirstAsync(u => u.Id == pr.UserId);
            return Results.Ok(new { user.Email, user.Name });
        });

        limited.MapPost("/reset", async (ResetPasswordRequest r, AppDbContext db, TokenService tokens, IConfiguration cfg, HttpContext http) =>
        {
            var pr = await FindResetAsync(db, r.Token);
            if (pr == null) return Results.BadRequest(new { error = "This reset link is invalid, used or expired. Ask for a new one." });
            Db.Require(r.Password?.Length >= MinPassword, $"Password must be at least {MinPassword} characters.");
            var user = await db.Users.FirstAsync(u => u.Id == pr.UserId);
            user.PasswordHash = Hasher.HashPassword(user, r.Password!);
            pr.UsedAt = DateTimeOffset.UtcNow;
            await RevokeAllAsync(db, user); // signs the user out everywhere
            var tenant = await PickTenant(db, user.Id, null);
            await db.SaveChangesAsync();
            return await Issue(db, tokens, cfg, http, user, tenant);
        });

        limited.MapPost("/change-password", async (ChangePasswordRequest r, AppDbContext db, TokenService tokens, IConfiguration cfg, HttpContext http, ITenantContext t) =>
        {
            if (t.UserId is not { } uid) return Results.Unauthorized();
            var user = await db.Users.FirstAsync(u => u.Id == uid);
            if (Hasher.VerifyHashedPassword(user, user.PasswordHash, r.CurrentPassword ?? "") == PasswordVerificationResult.Failed)
                return Results.BadRequest(new { error = "Your current password is wrong." });
            Db.Require(r.NewPassword?.Length >= MinPassword, $"New password must be at least {MinPassword} characters.");
            user.PasswordHash = Hasher.HashPassword(user, r.NewPassword!);
            await RevokeAllAsync(db, user); // other devices must sign in again; this one gets a fresh session below
            var tenant = await PickTenant(db, uid, t.TenantId == Guid.Empty ? null : t.TenantId);
            await db.SaveChangesAsync();
            return await Issue(db, tokens, cfg, http, user, tenant);
        }).RequireAuthorization();

        g.MapGet("/me", async (AppDbContext db, IConfiguration cfg, RequestSession t) =>
        {
            if (t.UserId is not { } uid) return Results.Unauthorized();
            var user = await db.Users.FirstAsync(u => u.Id == uid);
            return Results.Ok(await Session(db, cfg, user, t.TenantId));
        }).RequireAuthorization();
    }

    /// <summary>Makes a one-time reset link valid for 24 hours. Older unused links for the same user stop working.</summary>
    public static async Task<string> CreateResetLinkAsync(AppDbContext db, IConfiguration cfg, Guid userId, Guid createdBy)
    {
        foreach (var old in await db.PasswordResets.Where(x => x.UserId == userId && x.UsedAt == null).ToListAsync())
            old.UsedAt = DateTimeOffset.UtcNow;
        var raw = TokenService.NewSecret();
        db.PasswordResets.Add(new PasswordReset { UserId = userId, TokenHash = TokenService.Hash(raw), ExpiresAt = DateTimeOffset.UtcNow.AddHours(24), CreatedBy = createdBy });
        await db.SaveChangesAsync();
        return $"{cfg["App:WebUrl"]}/#/reset/{raw}";
    }

    private static Task<PasswordReset?> FindResetAsync(AppDbContext db, string token)
    {
        var hash = TokenService.Hash(token ?? "");
        return db.PasswordResets.FirstOrDefaultAsync(x => x.TokenHash == hash && x.UsedAt == null && x.ExpiresAt > DateTimeOffset.UtcNow);
    }

    private static async Task RevokeAllAsync(AppDbContext db, User user)
    {
        user.SessionVersion++; // access tokens that are already out stop working too
        foreach (var rt in await db.RefreshTokens.Where(x => x.UserId == user.Id && x.RevokedAt == null).ToListAsync())
            rt.RevokedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>The wanted business if this user may work in it (never a different one); without a wish, the first one they joined.</summary>
    private static async Task<Tenant?> PickTenant(AppDbContext db, Guid userId, Guid? wanted) =>
        await (from m in db.Memberships
               join t in db.Tenants on m.TenantId equals t.Id
               where m.UserId == userId && m.Active && (wanted == null || m.TenantId == wanted)
               orderby m.CreatedAt
               select t).FirstOrDefaultAsync();

    private static async Task<object> Session(AppDbContext db, IConfiguration cfg, User user, Guid tenantId)
    {
        var ms = await (from m in db.Memberships
                        join t in db.Tenants on m.TenantId equals t.Id
                        where m.UserId == user.Id && m.Active
                        select new { tenantId = t.Id, name = t.Name, m.Role, t.Plan, t.Status, t.TrialEndsOn, t.PaidUntil, m.StaffId }).ToListAsync();
        var current = ms.FirstOrDefault(x => x.tenantId == tenantId);
        // the web menu is built from this list, so it always matches what the API allows
        string[] modules = current == null ? [] : Plans.Modules.GetValueOrDefault(current.Plan, []);
        var readOnly = current == null ? null : ActiveTenantFilter.WhyReadOnly(await db.Tenants.AsNoTracking().FirstAsync(x => x.Id == tenantId), cfg);
        return new { user = new { user.Id, user.Email, user.Name, user.IsSuperAdmin }, current, modules, readOnly, businesses = ms };
    }

    private static async Task<IResult> Issue(AppDbContext db, TokenService tokens, IConfiguration cfg, HttpContext http, User user, Tenant? tenant)
    {
        var raw = TokenService.NewSecret();
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id, TenantId = tenant?.Id ?? Guid.Empty, TokenHash = TokenService.Hash(raw),
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(cfg.GetValue("Jwt:RefreshDays", 30)),
        });
        await db.SaveChangesAsync();
        http.Response.Cookies.Append(RefreshCookie, raw, new CookieOptions
        {
            HttpOnly = true, Secure = true, Path = "/api/v1/auth",
            SameSite = Enum.TryParse<SameSiteMode>(cfg["App:CookieSameSite"], out var ss) ? ss : SameSiteMode.Lax,
            Expires = DateTimeOffset.UtcNow.AddDays(cfg.GetValue("Jwt:RefreshDays", 30)),
        });
        return Results.Ok(new { accessToken = tokens.AccessToken(user, tenant), session = await Session(db, cfg, user, tenant?.Id ?? Guid.Empty) });
    }
}
