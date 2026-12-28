using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ProBookz.Infrastructure;

/// <summary>Atomic per-tenant document numbers (INV-00001 …). Safe when two users save at the same moment.</summary>
public sealed class NumberService(AppDbContext db)
{
    public async Task<string> NextAsync(string series, CancellationToken ct = default)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        cmd.CommandText = """
            INSERT INTO number_series (tenant_id, series, next_value) VALUES (@t, @s, 1)
            ON CONFLICT (tenant_id, series) DO UPDATE SET next_value = number_series.next_value + 1
            RETURNING next_value
            """;
        var pt = cmd.CreateParameter(); pt.ParameterName = "t"; pt.Value = db.TenantId; cmd.Parameters.Add(pt);
        var ps = cmd.CreateParameter(); ps.ParameterName = "s"; ps.Value = series; cmd.Parameters.Add(ps);
        var value = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));

        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.TenantId == db.TenantId, ct);
        var prefix = settings?.Prefixes.GetValueOrDefault(series) ?? series + "-";
        return prefix + value.ToString("D5");
    }
}
