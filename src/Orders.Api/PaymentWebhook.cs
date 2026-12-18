using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Orders.Api;

public static class PaymentWebhook
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static async Task<IResult> Receive(HttpContext http, Store db, IConfiguration config, CancellationToken ct)
    {
        using var body = new MemoryStream();
        await http.Request.Body.CopyToAsync(body, ct);
        var bytes = body.ToArray();
        var header = http.Request.Headers["X-Payment-Signature"];
        if (header.Count != 1 || header[0] is not { Length: 64 } signature)
            return Results.Unauthorized();

        var supplied = new byte[32];
        if (Convert.FromHexString(signature, supplied, out _, out _) != System.Buffers.OperationStatus.Done)
            return Results.Unauthorized();
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(config["Payments:Secret"]!), bytes);
        if (!CryptographicOperations.FixedTimeEquals(supplied, mac)) return Results.Unauthorized();

        Confirmation? evt;
        try { evt = JsonSerializer.Deserialize<Confirmation>(bytes, Json); }
        catch (JsonException) { return Results.Problem(statusCode: 400, detail: "Evento malformado."); }
        if (evt is null || evt.EventId == Guid.Empty || evt.OrderId == Guid.Empty || evt.Sequence <= 0 ||
            evt.Type is not ("payment.approved" or "payment.failed"))
            return Results.Problem(statusCode: 400, detail: "Evento de pagamento inválido.");

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var seen = await db.Receipts.FindAsync([evt.EventId], ct);
            if (seen is not null)
                return seen.OrderId == evt.OrderId && seen.Type == evt.Type && seen.Sequence == evt.Sequence
                    ? Results.NoContent() : Results.Problem(statusCode: 409, detail: "Identidade do evento em conflito.");

            var order = await db.Orders.FindAsync([evt.OrderId], ct);
            if (order is null) return Results.NotFound();
            var target = evt.Type == "payment.approved" ? OrderStatus.Paid : OrderStatus.Failed;
            db.Add(new Receipt { EventId = evt.EventId, OrderId = evt.OrderId, Type = evt.Type, Sequence = evt.Sequence });
            if (order.Apply(target, evt.Sequence) && target == OrderStatus.Paid)
                db.Add(new OutboxMessage { OrderId = order.Id, Type = "OrderPaid", CorrelationId = http.TraceIdentifier });

            try
            {
                await db.SaveChangesAsync(ct);
                return Results.NoContent();
            }
            catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException ||
                Store.IsDuplicate(ex, "pk_receipt") || Store.IsDuplicate(ex, "IX_Outbox_OrderId_Type"))
            {
                db.ChangeTracker.Clear();
            }
        }
        return Results.Problem(statusCode: 503, detail: "Confirmações concorrentes. Reenvie o evento.");
    }
}
