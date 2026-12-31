using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProBookz.Application;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Common;

/// <summary>
/// A POST with an Idempotency-Key is saved once (GAP-027). The key, the data and the answer are saved in one transaction: a double click waits for the first
/// request and gets its answer, a repeat after a lost connection gets the stored answer, and a request that failed leaves no key behind. Without the header
/// nothing changes. Only for groups that call <see cref="SaveOnceExtensions.SaveOnce"/>; the answers are stored, so never use it where an answer holds a secret link.
/// </summary>
public sealed class SaveOnceFilter(AppDbContext db, ITenantContext tenant) : IEndpointFilter
{
    public const string Header = "Idempotency-Key";
    private const string BodyHash = "SaveOnce.BodyHash";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The body can be read only once, so its hash is taken before the endpoint reads it.</summary>
    public static async Task HashBody(HttpContext http, RequestDelegate next)
    {
        if (HttpMethods.IsPost(http.Request.Method) && http.Request.Headers.ContainsKey(Header) && !http.Request.HasFormContentType)
        {
            http.Request.EnableBuffering();
            http.Items[BodyHash] = Convert.ToHexString(await SHA256.HashDataAsync(http.Request.Body));
            http.Request.Body.Position = 0;
        }
        await next(http);
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        if (http.Items[BodyHash] is not string hash) return await next(ctx);
        var key = http.Request.Headers[Header].ToString();
        Db.Require(key.Length is >= 16 and <= 80, "The Idempotency-Key must have 16 to 80 characters.");
        var request = $"{http.Request.Path} {hash}";

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SavedRequests.Where(x => x.CreatedAt < DateTimeOffset.UtcNow.AddDays(-30)).ExecuteDeleteAsync();
        // waits here while another request with the same key is still working
        var isNew = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO saved_requests (id, tenant_id, created_at, key, user_id, request, status, response)
            VALUES ({Guid.NewGuid()}, {db.TenantId}, {DateTimeOffset.UtcNow}, {key}, {tenant.UserId}, {request}, 0, '') ON CONFLICT (tenant_id, key) DO NOTHING
            """) == 1;
        if (!isNew)
        {
            var saved = await db.SavedRequests.AsNoTracking().SingleAsync(x => x.Key == key);
            if (saved.Request != request || saved.UserId != tenant.UserId)
                return Results.Json(new { error = "This Idempotency-Key was already used for another request. Nothing was saved.", code = "key_reused" }, statusCode: 409);
            http.Response.Headers["Idempotent-Replay"] = "true";
            return saved.Response == "" ? Results.StatusCode(saved.Status) : Results.Text(saved.Response, "application/json", statusCode: saved.Status);
        }

        var result = await next(ctx);
        var status = (result as IStatusCodeHttpResult)?.StatusCode ?? 200;
        if (status >= 400) return result; // refused: the transaction ends without saving
        var value = result is IResult ? (result as IValueHttpResult)?.Value : result;
        var response = value == null ? "" : JsonSerializer.Serialize(value, value.GetType(), Json);
        await db.SavedRequests.Where(x => x.Key == key).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status).SetProperty(x => x.Response, response));
        await tx.CommitAsync();
        return result;
    }
}

public static class SaveOnceExtensions
{
    public static RouteGroupBuilder SaveOnce(this RouteGroupBuilder g) => g.AddEndpointFilter<RouteGroupBuilder, SaveOnceFilter>();
}
