using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;

namespace ProBookz.Infrastructure;

/// <summary>
/// Checks every entry inside SaveChanges, so bulk entry, quick entry, invoices, work items and corrections follow the same rules: the amounts, and
/// what an approval covers. An entry with the final approval is locked; a change after the first approval cancels it (GAP-012).
/// While approvals are switched off a finally approved entry can be changed. It keeps counting, but not under the names of people who approved other figures.
/// </summary>
public static class EntryGuard
{
    public static async Task CheckAsync(AppDbContext db, CancellationToken ct)
    {
        var agentCards = new HashSet<Guid>();
        bool? approvals = null;
        foreach (var e in db.ChangeTracker.Entries<Record>().Where(e => e.State is EntityState.Added or EntityState.Modified && e.Entity.DeletedAt == null).ToList())
        {
            var r = e.Entity;
            var old = e.State == EntityState.Modified ? (Record)e.OriginalValues.ToObject() : null;
            if (EntryRules.Problem(r, old) is { } problem) throw new BusinessRuleException(problem);
            if (old != null && ApprovalRules.Breaks(old, r))
            {
                approvals ??= await db.Settings.Where(s => s.TenantId == db.TenantId).Select(s => (bool?)s.Approvals).FirstOrDefaultAsync(ct) ?? false;
                var final = old.Status == RecordStatus.CfoApproved;
                if (final && approvals == true) throw new BusinessRuleException(ApprovalRules.Locked(r.TxnNo));
                // an entry saved while approvals were off has no names and nothing to cancel
                if (!final || old.ManagerApprovedAt != null || old.FinalApprovedAt != null)
                {
                    // through the change tracker, so that the audit row of this save has it too
                    if (!final) e.Property(x => x.Status).CurrentValue = RecordStatus.Pending;
                    e.Property(x => x.ManagerApprovedAt).CurrentValue = null;
                    e.Property(x => x.ManagerApprovedBy).CurrentValue = null;
                    e.Property(x => x.FinalApprovedAt).CurrentValue = null;
                    e.Property(x => x.FinalApprovedBy).CurrentValue = null;
                    db.AddAudit("approval_cancelled", nameof(Record), r.Id, new { r.TxnNo, reason = final ? "The entry was changed while approvals were switched off." : "The entry was changed after the first approval.", fields = ApprovalRules.Changed(old, r) });
                }
            }
            // paid with an agent's card: without the agent we would owe the money to nobody and no report would show it
            if (r is { AgentId: null, CashBookId: { } book } && (old == null || old.CashBookId != book || old.AgentId != null)) agentCards.Add(book);
        }
        if (agentCards.Count > 0 && await db.CashBooks.Where(c => agentCards.Contains(c.Id) && c.IsServiceAgentCard).Select(c => c.Name).FirstOrDefaultAsync(ct) is { } name)
            throw new BusinessRuleException($"{name} is an agent's card. Choose the agent, so that the amount we owe is saved.");
    }
}
