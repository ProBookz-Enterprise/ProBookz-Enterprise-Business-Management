using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <summary>Scanned documents attached to records (passport, visa, EID, licence, receipts…).</summary>
public static class FileEndpoints
{
    private const long MaxFileBytes = 10 * 1024 * 1024;

    public static void MapFileEndpoints(this RouteGroupBuilder t)
    {
        var g = t.MapGroup("/files").WithTags("Files");

        g.MapGet("", async (string ownerType, Guid ownerId, AppDbContext db, ITenantContext tc) =>
        {
            await CheckOwnerAsync(db, tc, ownerType, ownerId);
            return await db.Files.AsNoTracking().Where(f => f.OwnerType == ownerType && f.OwnerId == ownerId)
                .OrderByDescending(f => f.CreatedAt)
                .Select(f => new { f.Id, f.FileName, f.ContentType, f.Size, f.CreatedAt, f.UploadedBy }) // never the bytes in a list
                .ToListAsync();
        });

        // multipart/form-data: ownerType, ownerId, file. Read by hand so no antiforgery token is needed (API uses bearer tokens, not cookies).
        g.MapPost("", async (HttpRequest req, AppDbContext db, ITenantContext tc, IConfiguration cfg) =>
        {
            Db.Require(req.HasFormContentType, "Send the file as a form upload.");
            var form = await req.ReadFormAsync();
            var ownerType = form["ownerType"].ToString();
            Db.Require(Guid.TryParse(form["ownerId"].ToString(), out var ownerId), "Missing record.");
            var file = form.Files.GetFile("file");
            Db.Require(file != null && file.Length > 0, "Choose a file.");
            Db.Require(file!.Length <= MaxFileBytes, "The file is larger than 10 MB.");
            await CheckOwnerAsync(db, tc, ownerType, ownerId);

            var limitMb = cfg.GetValue("App:MaxStorageMb", 2048);
            var used = await db.Files.SumAsync(f => (long?)f.Size) ?? 0;
            Db.Require(used + file.Length <= limitMb * 1024L * 1024L, $"Your business has used its {limitMb} MB of document storage. Delete old scans or contact ProBookz.");

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            var bytes = ms.ToArray();
            var type = Sniff(bytes) ?? throw new BusinessRuleException("Only PDF, JPG, PNG or WEBP files can be uploaded.");

            var name = Path.GetFileName(file.FileName);
            if (string.IsNullOrWhiteSpace(name)) name = "scan";
            if (name.Length > 150) name = name[^150..];
            var f = new StoredFile { OwnerType = ownerType, OwnerId = ownerId, FileName = name, ContentType = type, Size = bytes.LongLength, Data = bytes, UploadedBy = tc.UserId };
            db.Files.Add(f);
            db.AuditLogs.Add(Audit(tc, "added", f));
            await db.SaveChangesAsync();
            return Results.Ok(new { f.Id, f.FileName, f.ContentType, f.Size, f.CreatedAt, f.UploadedBy });
        });

        g.MapGet("/{id:guid}", async (Guid id, AppDbContext db, ITenantContext tc, HttpResponse res) =>
        {
            var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (f == null) return Results.NotFound(new { error = "File not found." });
            await CheckOwnerAsync(db, tc, f.OwnerType, f.OwnerId);
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers.CacheControl = "private, no-store";
            return Results.File(f.Data, f.ContentType, f.FileName);
        });

        g.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ITenantContext tc) =>
        {
            var f = await db.Files.FirstOrDefaultAsync(x => x.Id == id);
            if (f == null) return Results.NotFound();
            await CheckOwnerAsync(db, tc, f.OwnerType, f.OwnerId);
            Db.Require(f.UploadedBy == tc.UserId || Roles.Managers.Contains(tc.Role), "Only the person who uploaded it or a manager can delete this file.");
            db.Files.Remove(f);
            db.AuditLogs.Add(Audit(tc, "deleted", f));
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }

    /// <summary>The record must exist in this business (tenant filter applies). Staff HR files are for managers only.</summary>
    private static async Task CheckOwnerAsync(AppDbContext db, ITenantContext tc, string ownerType, Guid ownerId)
    {
        Db.Require(FileOwners.All.Contains(ownerType), "Unknown record type.");
        var (module, roles) = ownerType switch
        {
            "entity-document" or "company-employee" or "tracked-document" => ("documents", Roles.All),
            "office-document" => ("office", Roles.Office),
            "expense" => ("money", Roles.Office),
            "customer" => ("customers", Roles.Office),
            _ => ("core", Roles.All),
        };
        Db.Require(Plans.Includes(tc.Plan, module) && roles.Contains(tc.Role), "You don't have permission for these files.");
        if (ownerType == "staff")
            Db.Require(Roles.Managers.Contains(tc.Role) || tc.StaffId == ownerId, "Only managers can see staff files.");
        var exists = ownerType switch
        {
            "entity-document" => await db.EntityDocuments.AnyAsync(x => x.Id == ownerId),
            "staff" => await db.Staff.AnyAsync(x => x.Id == ownerId),
            "tracked-document" => await db.TrackedDocuments.AnyAsync(x => x.Id == ownerId),
            "office-document" => await db.OfficeDocuments.AnyAsync(x => x.Id == ownerId),
            "expense" => await db.Expenses.AnyAsync(x => x.Id == ownerId),
            "customer" => await db.Customers.AnyAsync(x => x.Id == ownerId),
            "company-employee" => await db.CompanyEmployees.AnyAsync(x => x.Id == ownerId),
            _ => false,
        };
        Db.Require(exists, "Record not found.");
        if (ownerType == "expense" && !Roles.Finance.Contains(tc.Role))
            Db.Require(!await db.Expenses.AnyAsync(x => x.Id == ownerId && (x.PayrollLineId != null || x.HrStaffId != null)), "Only managers and finance can see salary files.");
    }

    /// <summary>Decides the type from the file's first bytes, not from what the browser claims.</summary>
    public static string? Sniff(byte[] b)
    {
        bool Starts(params byte[] sig) => b.Length >= sig.Length && b.AsSpan(0, sig.Length).SequenceEqual(sig);
        if (Starts(0x25, 0x50, 0x44, 0x46, 0x2D)) return "application/pdf";         // %PDF-
        if (Starts(0xFF, 0xD8, 0xFF)) return "image/jpeg";
        if (Starts(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)) return "image/png";
        if (b.Length >= 12 && Starts(0x52, 0x49, 0x46, 0x46) && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return "image/webp"; // RIFF....WEBP
        return null;
    }

    private static AuditLog Audit(ITenantContext tc, string action, StoredFile f) => new()
    {
        TenantId = tc.TenantId, UserId = tc.UserId, Action = action, EntityType = nameof(StoredFile), EntityId = f.Id,
        Changes = JsonSerializer.Serialize(new { f.OwnerType, f.OwnerId, f.FileName, f.Size }),
    };
}
