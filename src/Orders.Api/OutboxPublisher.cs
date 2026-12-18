using Microsoft.EntityFrameworkCore;

namespace Orders.Api;

public sealed class OutboxPublisher(Store db, ILogger<OutboxPublisher> log)
{
    public async Task<bool> RunOnce(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.Outbox.FromSqlRaw("""
            SELECT * FROM "Outbox" WHERE "PublishedAt" IS NULL
            ORDER BY "OccurredAt", "Id" LIMIT 32 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (rows.Count == 0) return false;

        using var activity = Telemetry.Activities.StartActivity("outbox.publish");
        foreach (var row in rows)
        {
            // PostgreSQL releases NOTIFY at commit. The durable row contains the full event.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_notify('order_paid', {row.Id.ToString()})", ct);
            row.PublishedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        Telemetry.EventsPublished.Add(rows.Count);
        foreach (var row in rows)
            log.LogInformation("Publicado {EventType} {EventId} do pedido {OrderId} com correlação {CorrelationId}",
                row.Type, row.Id, row.OrderId, row.CorrelationId);
        return true;
    }
}
