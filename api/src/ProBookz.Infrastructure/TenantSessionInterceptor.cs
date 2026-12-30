using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ProBookz.Infrastructure;

/// <summary>
/// Tells PostgreSQL which business is working, each time a connection is opened. The row-level security policies
/// (migration TenantRowSecurity) read it, so a query that forgets its tenant filter still returns nothing from another business.
/// Npgsql clears the value when the connection goes back to the pool.
/// </summary>
public sealed class TenantSessionInterceptor : DbConnectionInterceptor
{
    public static readonly TenantSessionInterceptor Instance = new();

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (eventData.Context is not AppDbContext db) return;
        using var cmd = Command(connection, db);
        cmd.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken ct = default)
    {
        if (eventData.Context is AppDbContext db) await ApplyAsync(connection, db, ct);
    }

    internal static async Task ApplyAsync(DbConnection connection, AppDbContext db, CancellationToken ct = default)
    {
        await using var cmd = Command(connection, db);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static DbCommand Command(DbConnection connection, AppDbContext db)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT set_config('app.tenant_id', @t, false), set_config('app.platform_read', @p, false)";
        var t = cmd.CreateParameter(); t.ParameterName = "t"; t.Value = db.TenantId == Guid.Empty ? "" : db.TenantId.ToString(); cmd.Parameters.Add(t);
        var p = cmd.CreateParameter(); p.ParameterName = "p"; p.Value = db.PlatformRead ? "on" : ""; cmd.Parameters.Add(p);
        return cmd;
    }
}
