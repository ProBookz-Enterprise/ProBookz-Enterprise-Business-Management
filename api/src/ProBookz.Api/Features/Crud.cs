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
    /// <summary>Refuses a change this user may not make. The first argument is the saved row, or null for a new one.</summary>
    public Func<T?, T, ITenantContext, string?>? Guard { get; init; }
    /// <summary>Runs before the new values are copied, in the same transaction (saved row, new values).</summary>
    public Func<T, T, AppDbContext, Task>? BeforeUpdate { get; init; }
    public Func<T, AppDbContext, Task>? BeforeDelete { get; init; }
    /// <summary>Lists with opening balances: wait for a running save of opening balances, and the other way round.</summary>
    public bool LockAccounts { get; init; }
    /// <summary>For archivable tables: a reason why this row can't be archived now.</summary>
    public Func<T, AppDbContext, Task<string?>>? CanArchive { get; init; }
    /// <summary>Writes the whole row, old and new, to the audit log (rows with inner lists, which the normal audit does not see).</summary>
    public bool AuditWhole { get; init; }
    public Func<T, AppDbContext, Task<string?>>? Validate { get; init; }
    public Func<T, AppDbContext, Task<string?>>? CanDelete { get; init; }
    public Func<T, AppDbContext, NumberService, Task>? BeforeCreate { get; init; }
    public Func<IQueryable<T>, IQueryable<T>>? Order { get; init; }
}

/// <summary>Standard list/get/create/update/delete for simple tables (lists, documents, office items…).</summary>
public static class Crud
{
    private static readonly HashSet<string> Protected = ["Id", "TenantId", "CreatedAt", "DeletedAt", "UserId", nameof(IArchivable.ArchivedAt), nameof(IArchivable.ArchiveReason), nameof(IVersioned.RowVersion)];

    public static RouteGroupBuilder MapCrud<T>(this RouteGroupBuilder parent, string path, CrudOptions<T>? options = null) where T : TenantEntity
    {
        var o = options ?? new CrudOptions<T>();
        var g = parent.MapGroup(path).WithTags(typeof(T).Name);
        if (o.Module != null) g.RequireModule(o.Module);
        g.SaveOnce();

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
            await using var tx = await db.BeginAsync();
            if (o.LockAccounts) await db.LockBusinessAsync();
            if (body is ISoftDelete sd) sd.DeletedAt = null;
            if (body is IArchivable ar) { ar.ArchivedAt = null; ar.ArchiveReason = ""; }
            if (o.Guard?.Invoke(null, body, db.Tenant) is { } no) return Results.BadRequest(new { error = no });
            if (o.Validate != null && await o.Validate(body, db) is { } err) return Results.BadRequest(new { error = err });
            if (o.BeforeCreate != null) await o.BeforeCreate(body, db, numbers);
            db.Add(body);
            if (o.AuditWhole) db.AddAudit("added", typeof(T).Name, body.Id, body);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(body);
        };
        var post = g.MapPost("", onPost);

        Delegate onPut = async (Guid id, T body, AppDbContext db) =>
        {
            await using var tx = await db.BeginAsync();
            if (o.LockAccounts) await db.LockBusinessAsync();
            var existing = await rows(db).FirstOrDefaultAsync(x => x.Id == id);
            if (existing == null) return Results.NotFound();
            if (existing is IVersioned saved && body is IVersioned { RowVersion: > 0 } sent) Db.Expect(saved, sent.RowVersion);
            if (existing is IArchivable { ArchivedAt: not null }) return Results.BadRequest(new { error = "This is archived. Restore it before you change it." });
            if (o.Guard?.Invoke(existing, body, db.Tenant) is { } no) return Results.BadRequest(new { error = no });
            var before = o.AuditWhole ? System.Text.Json.JsonSerializer.SerializeToNode(existing) : null;
            if (o.BeforeUpdate != null) await o.BeforeUpdate(existing, body, db);
            CopyInto(existing, body);
            if (o.Validate != null && await o.Validate(existing, db) is { } err) return Results.BadRequest(new { error = err });
            if (o.AuditWhole) db.AddAudit("modified", typeof(T).Name, id, new { from = before, to = existing });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(existing);
        };
        var put = g.MapPut("{id:guid}", onPut);

        var del = g.MapDelete("{id:guid}", async (Guid id, AppDbContext db) =>
        {
            await using var tx = await db.BeginAsync();
            if (o.LockAccounts) await db.LockBusinessAsync();
            var existing = await rows(db).FirstOrDefaultAsync(x => x.Id == id);
            if (existing == null) return Results.NotFound();
            if (o.CanDelete != null && await o.CanDelete(existing, db) is { } err) return Results.BadRequest(new { error = err });
            if (o.BeforeDelete != null) await o.BeforeDelete(existing, db);
            if (o.AuditWhole) db.AddAudit("deleted", typeof(T).Name, id, existing);
            if (existing is ISoftDelete sd) sd.DeletedAt = DateTimeOffset.UtcNow;
            else db.Remove(existing);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.NoContent();
        });

        if (typeof(IArchivable).IsAssignableFrom(typeof(T)))
        {
            var archive = g.MapPost("{id:guid}/archive", async (Guid id, ArchiveInput input, AppDbContext db) =>
            {
                await using var tx = await db.BeginAsync();
                if (o.LockAccounts) await db.LockBusinessAsync();
                var x = await rows(db).FirstOrDefaultAsync(r => r.Id == id);
                if (x == null) return Results.NotFound();
                var a = (IArchivable)x;
                var reason = input.Reason?.Trim() ?? "";
                if (input.Archive)
                {
                    Db.Require(a.ArchivedAt == null, "This is already archived.");
                    Db.Require(reason.Length is >= 3 and <= 300, "Enter a reason.");
                    if (o.CanArchive != null && await o.CanArchive(x, db) is { } err) return Results.BadRequest(new { error = err });
                }
                (a.ArchivedAt, a.ArchiveReason) = input.Archive ? ((DateTimeOffset?)DateTimeOffset.UtcNow, reason) : (null, "");
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(x);
            });
            if ((o.WriteRoles ?? o.ReadRoles) is { } roles) archive.RequireRoles(roles);
        }

        if ((o.WriteRoles ?? o.ReadRoles) is { } writers) { post.RequireRoles(writers); put.RequireRoles(writers); del.RequireRoles(writers); }
        return g;
    }

    public sealed record ArchiveInput(bool Archive, string? Reason);

    public static void CopyInto<T>(T target, T source)
    {
        foreach (var p in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (p.CanRead && p.CanWrite && !Protected.Contains(p.Name)) p.SetValue(target, p.GetValue(source));
    }
}
