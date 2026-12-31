using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ProBookz.Application;
using ProBookz.Domain.Entities;

namespace ProBookz.Infrastructure;

/// <summary>Checks the money of every entry inside SaveChanges, so bulk entry, quick entry, invoices, work items and corrections follow the same rules.</summary>
public static class EntryGuard
{
    public static async Task CheckAsync(AppDbContext db, CancellationToken ct)
    {
        var agentCards = new HashSet<Guid>();
        foreach (var e in db.ChangeTracker.Entries<Record>().Where(e => e.State is EntityState.Added or EntityState.Modified && e.Entity.DeletedAt == null))
        {
            var r = e.Entity;
            var old = e.State == EntityState.Modified ? (Record)e.OriginalValues.ToObject() : null;
            if (EntryRules.Problem(r, old) is { } problem) throw new BusinessRuleException(problem);
            // paid with an agent's card: without the agent we would owe the money to nobody and no report would show it
            if (r is { AgentId: null, CashBookId: { } book } && (old == null || old.CashBookId != book || old.AgentId != null)) agentCards.Add(book);
        }
        if (agentCards.Count > 0 && await db.CashBooks.Where(c => agentCards.Contains(c.Id) && c.IsServiceAgentCard).Select(c => c.Name).FirstOrDefaultAsync(ct) is { } name)
            throw new BusinessRuleException($"{name} is an agent's card. Choose the agent, so that the amount we owe is saved.");
    }
}
