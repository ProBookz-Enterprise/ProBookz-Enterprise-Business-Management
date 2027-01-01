using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <summary>One entry as the person saw it. A missing version can be sent, so that it gets a clear answer instead of counting as version 0; it is always refused.</summary>
public sealed record ReviewRow(Guid Id, uint? Version);
/// <summary>Step: manager | final | reject | reopen.</summary>
public sealed record ReviewInput(string Step, List<ReviewRow>? Rows, string? Reason = null);

/// <summary>
/// Decisions on entries: first approval, final approval, rejection and reopening. A decision counts for exactly the rows and versions that were sent:
/// when one of them was changed, decided or is not allowed, nothing is saved (GAP-012, GAP-014). Every row gets its own audit row.
/// </summary>
public sealed class ReviewService(AppDbContext db, ITenantContext tenant)
{
    public const int MaxRows = 1000;

    public async Task<List<Record>> DecideAsync(string step, List<ReviewRow> rows, string? reason)
    {
        Db.Require(step is "manager" or "final" or "reject" or "reopen", "Unknown step.");
        Db.Require(rows.Count > 0, "Choose at least one entry.");
        Db.Require(rows.Count <= MaxRows, $"Choose up to {MaxRows} entries at a time.");
        foreach (var r in rows) Db.Seen(r.Version); // here and not in the routes, so that no way of deciding can leave it out
        var why = step is "reject" or "reopen" ? Db.Reason(reason) : "";
        var ids = rows.Select(r => r.Id).Distinct().ToList();
        await using var tx = await db.BeginAsync();
        var settings = await db.SettingsAsync();
        var found = await db.Records.Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id);
        Db.Require(found.Count == ids.Count, "One of the entries was deleted. Reload the list and choose again.");
        if (rows.Any(r => r.Version != found[r.Id].RowVersion)) throw new DbUpdateConcurrencyException();

        var now = DateTimeOffset.UtcNow;
        foreach (var r in ids.Select(id => found[id]))
        {
            var from = r.Status;
            switch (step)
            {
                case "manager":
                    Db.Require(r.Status == RecordStatus.Pending, $"{r.TxnNo}: nothing to approve in this step.");
                    r.Approve(tenant.UserId, now);
                    break;
                case "final":
                    Db.Require(r.Status == RecordStatus.ManagerApproved, r.Status == RecordStatus.Pending ? $"{r.TxnNo} needs the first approval before the final one." : $"{r.TxnNo}: nothing to approve in this step.");
                    Db.Require(Roles.Approvers.Contains(tenant.Role), "Final approval needs the owner or CFO.");
                    Db.Require(!settings.TwoPeople || r.ManagerApprovedBy == null || r.ManagerApprovedBy != tenant.UserId, $"{r.TxnNo}: you gave the first approval, so another person must give the final one.");
                    r.Approve(tenant.UserId, now);
                    break;
                case "reject":
                    Db.Require(r.Status != RecordStatus.Rejected, $"{r.TxnNo}: this entry is already rejected.");
                    // the final approval can be taken back only by who may give it
                    Db.Require(!settings.Approvals || r.Status != RecordStatus.CfoApproved || Roles.Approvers.Contains(tenant.Role), $"{r.TxnNo} has the final approval. Only the owner or CFO can reject it.");
                    r.Reject(tenant.UserId, now, why);
                    break;
                case "reopen":
                    Db.Require(settings.Approvals, "Approvals are off, so entries can be changed without reopening them.");
                    Db.Require(r.Status is RecordStatus.ManagerApproved or RecordStatus.CfoApproved, $"{r.TxnNo} is not approved.");
                    Db.Require(r.Status != RecordStatus.CfoApproved || Roles.Approvers.Contains(tenant.Role), $"{r.TxnNo} has the final approval. Only the owner or CFO can reopen it.");
                    r.Reopen();
                    break;
            }
            db.AddAudit(step switch { "manager" => "approved", "final" => "approved_final", "reject" => "rejected", _ => "reopened" }, nameof(Record), r.Id,
                new { r.TxnNo, from, to = r.Status, reason = why, together = ids.Count });
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return ids.Select(id => found[id]).ToList();
    }

    /// <summary>One entry; an approval goes one step further from where the entry is.</summary>
    public async Task<Record> DecideOneAsync(string step, Guid id, uint? version, string? reason)
    {
        Db.Seen(version);
        if (step == "approve")
        {
            var status = (await db.Records.GetAsync(id)).Status;
            Db.Require(status is RecordStatus.Pending or RecordStatus.ManagerApproved, "Nothing to approve.");
            step = status == RecordStatus.Pending ? "manager" : "final";
        }
        else await db.Records.GetAsync(id);
        return (await DecideAsync(step, [new(id, version)], reason)).Single();
    }

    /// <summary>Everything that happened to one entry, newest first, from the audit log.</summary>
    public async Task<object> HistoryAsync(Guid id)
    {
        var rows = await db.AuditLogs.AsNoTracking().Where(a => a.EntityId == id && a.EntityType == nameof(Record)).OrderByDescending(a => a.CreatedAt).Take(200).ToListAsync();
        var users = rows.Select(r => r.UserId).OfType<Guid>().Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => users.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name);
        return rows.Select(r => new { r.Id, r.CreatedAt, r.Action, user = r.UserId is { } u ? names.GetValueOrDefault(u, "?") : "", changes = JsonNode.Parse(r.Changes) }).ToList();
    }
}
