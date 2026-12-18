using Microsoft.EntityFrameworkCore;

namespace Orders.Api;

public sealed class PaymentDispatch(Store db, IHttpClientFactory clients, ILogger<PaymentDispatch> log)
{
    public async Task<bool> RunOnce(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var intent = await db.Charges.AsNoTracking().Where(c => !c.Completed && c.NextAttempt <= now)
            .OrderBy(c => c.NextAttempt).ThenBy(c => c.OrderId).FirstOrDefaultAsync(ct);
        if (intent is null) return false;

        var owned = db.Charges.Where(c => c.OrderId == intent.OrderId && c.Attempts == intent.Attempts && !c.Completed);
        var leaseUntil = now.AddSeconds(45);
        if (await owned.ExecuteUpdateAsync(s => s.SetProperty(c => c.NextAttempt, leaseUntil)
            .SetProperty(c => c.Attempts, c => c.Attempts + 1), ct) == 0) return true;

        using var scope = log.BeginScope(new Dictionary<string, object>
            { ["CorrelationId"] = intent.CorrelationId, ["OrderId"] = intent.OrderId });
        using var activity = Telemetry.Activities.StartActivity("payment.dispatch");
        activity?.SetTag("order.id", intent.OrderId);
        var total = await db.Orders.Where(o => o.Id == intent.OrderId).Select(o => o.Total).SingleAsync(ct);
        using var req = new HttpRequestMessage(HttpMethod.Post, "charges")
        {
            Content = JsonContent.Create(new { orderId = intent.OrderId, amount = total, currency = "BRL" })
        };
        req.Headers.Add("Idempotency-Key", intent.OrderId.ToString());
        req.Headers.Add("X-Correlation-ID", intent.CorrelationId);
        var lease = db.Charges.Where(c => c.OrderId == intent.OrderId && c.Attempts == intent.Attempts + 1);

        Telemetry.ChargeAttempts.Add(1);
        try
        {
            using var client = clients.CreateClient("gateway");
            using var response = await client.SendAsync(req, ct);
            response.EnsureSuccessStatusCode();
            await lease.ExecuteUpdateAsync(s => s.SetProperty(c => c.Completed, true), ct);
            log.LogInformation("Gateway aceitou a cobrança na tentativa {Attempt}", intent.Attempts + 1);
        }
        catch (Exception ex) when (ex is HttpRequestException or Polly.ExecutionRejectedException ||
            (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            var next = DateTimeOffset.UtcNow.AddSeconds(Math.Min(300, Math.Pow(2, Math.Min(9, intent.Attempts + 1))));
            await lease.ExecuteUpdateAsync(s => s.SetProperty(c => c.NextAttempt, next), ct);
            log.LogWarning(ex, "Cobrança pendente até {NextAttempt}", next);
        }
        return true;
    }
}
