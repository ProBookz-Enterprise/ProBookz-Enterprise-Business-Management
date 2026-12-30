using System.Reflection;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

public sealed class CrudOptions<T> where T : TenantEntity
{
    public string? Module { get; init; }
    /// <summary>Who may read the list. Empty = every member of the business.</summary>
    public string[]? ReadRoles { get; init; }
    public string[]? WriteRoles { get; init; }
    /// <summary>Limits which rows this user can see, change or delete (for example "my reminders").</summary>
    public Func<IQueryable<T>, ITenantContext, IQueryable<T>>? Scope { get; init; }
    /// <summary>Removes fields this user may not see.</summary>
    public Func<T, ITenantContext, object>? View { get; init; }
    public Func<T, AppDbContext, Task<string?>>? Validate { get; init; }
    public Func<T, AppDbContext, Task<string?>>? CanDelete { get; init; }
    public Func<T, AppDbContext, NumberService, Task>? BeforeCreate { get; init; }
    public Func<IQueryable<T>, IQueryable<T>>? Order { get; init; }
}

/// <summary>Standard list/get/create/update/delete for simple tables (lists, documents, office items…).</summary>
public static class Crud
{
    private static readonly HashSet<string> Protected = ["Id", "TenantId", "CreatedAt", "DeletedAt", "UserId"];

    public static RouteGroupBuilder MapCrud<T>(this RouteGroupBuilder parent, string path, CrudOptions<T>? options = null) where T : TenantEntity
    {
        var o = options ?? new CrudOptions<T>();
        var g = parent.MapGroup(path).WithTags(typeof(T).Name);
        if (o.Module != null) g.RequireModule(o.Module);

        IQueryable<T> rows(AppDbContext db) => o.Scope != null ? o.Scope(db.Set<T>(), db.Tenant) : db.Set<T>();

        var list = g.MapGet("", async (AppDbContext db) =>
        {
            var q = rows(db).AsNoTracking();
            var all = await (o.Order != null ? o.Order(q) : q.OrderByDescending(x => x.CreatedAt)).ToListAsync();
            return Results.Ok(o.View == null ? all : all.Select(x => o.View(x, db.Tenant)).ToList());
        });

        var one = g.MapGet("{id:guid}", async (Guid id, AppDbContext db) =>
            await rows(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id) is { } x ? Results.Ok(o.View == null ? x : o.View(x, db.Tenant)) : Results.NotFound());
        if (o.ReadRoles != null) { list.RequireRoles(o.ReadRoles); one.RequireRoles(o.ReadRoles); }

        // a separate variable, because the route analyzer of the SDK crashes (AD0001) on a body of a generic type
        Delegate onPost = async (T body, AppDbContext db, NumberService numbers) =>
        {
            body.Id = Guid.NewGuid();
            body.TenantId = db.TenantId;
            body.CreatedAt = DateTimeOffset.UtcNow;
            if (body is ISoftDelete sd) sd.DeletedAt = null;
            if (o.Validate != null && await o.Validate(body, db) is { } err) return Results.BadRequest(new { error = err });
            if (o.BeforeCreate != null) await o.BeforeCreate(body, db, numbers);
            db.Add(body);
            await db.SaveChangesAsync();
            return Results.Ok(body);
        };
        var post = g.MapPost("", onPost);

        Delegate onPut = async (Guid id, T body, AppDbContext db) =>
        {
            var existing = await rows(db).FirstOrDefaultAsync(x => x.Id == id);
            if (existing == null) return Results.NotFound();
            CopyInto(existing, body);
            if (o.Validate != null && await o.Validate(existing, db) is { } err) return Results.BadRequest(new { error = err });
            await db.SaveChangesAsync();
            return Results.Ok(existing);
        };
        var put = g.MapPut("{id:guid}", onPut);

        var del = g.MapDelete("{id:guid}", async (Guid id, AppDbContext db) =>
        {
            var existing = await rows(db).FirstOrDefaultAsync(x => x.Id == id);
            if (existing == null) return Results.NotFound();
            if (o.CanDelete != null && await o.CanDelete(existing, db) is { } err) return Results.BadRequest(new { error = err });
            if (existing is ISoftDelete sd) sd.DeletedAt = DateTimeOffset.UtcNow;
            else db.Remove(existing);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        if ((o.WriteRoles ?? o.ReadRoles) is { } writers) { post.RequireRoles(writers); put.RequireRoles(writers); del.RequireRoles(writers); }
        return g;
    }

    public static void CopyInto<T>(T target, T source)
    {
        foreach (var p in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (p.CanRead && p.CanWrite && !Protected.Contains(p.Name)) p.SetValue(target, p.GetValue(source));
    }
}
