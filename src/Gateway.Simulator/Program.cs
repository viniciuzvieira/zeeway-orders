using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddKeyPerFile("/run/orders-config", optional: true);
var connection = builder.Configuration.GetConnectionString("Orders")
    ?? throw new InvalidOperationException("Configure ConnectionStrings:Orders.");
var secret = builder.Configuration["Payments:Secret"];
if (secret is not { Length: >= 32 }) throw new InvalidOperationException("Configure Payments:Secret.");
var callback = builder.Configuration["Payments:CallbackUrl"] ?? "http://api:8080/webhooks/payments";
var behavior = builder.Configuration["Simulator:Mode"] ?? "approve";
if (behavior is not ("approve" or "decline" or "recover" or "slow" or "unavailable"))
    throw new InvalidOperationException("Modo do simulador desconhecido.");
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
builder.Services.AddHttpClient("callback", c => c.Timeout = TimeSpan.FromSeconds(5));
var app = builder.Build();
var source = app.Services.GetRequiredService<NpgsqlDataSource>();
await using (var init = source.CreateCommand("""
    CREATE SCHEMA IF NOT EXISTS simulator;
    CREATE TABLE IF NOT EXISTS simulator.charges (
        order_id uuid PRIMARY KEY, amount numeric NOT NULL, event_id uuid NOT NULL,
        event_type text NOT NULL, delivered boolean NOT NULL DEFAULT false
    )
    """))
    await init.ExecuteNonQueryAsync();

app.MapGet("/health/live", () => Results.Ok());
app.MapPost("/charges", async (Charge charge, HttpContext ctx, IHttpClientFactory clients, CancellationToken ct) =>
{
    if (ctx.Request.Headers["Idempotency-Key"].ToString() != charge.OrderId.ToString() ||
        charge.Amount <= 0 || charge.Currency != "BRL") return Results.BadRequest();

    if (behavior == "unavailable") return Results.StatusCode(503);
    var outcome = behavior == "decline" ? "payment.failed" : "payment.approved";
    await using var insert = source.CreateCommand("""
        INSERT INTO simulator.charges(order_id, amount, event_id, event_type)
        VALUES ($1, $2, $3, $4) ON CONFLICT (order_id) DO NOTHING
        """);
    insert.Parameters.AddWithValue(charge.OrderId);
    insert.Parameters.AddWithValue(charge.Amount);
    insert.Parameters.AddWithValue(Guid.NewGuid());
    insert.Parameters.AddWithValue(outcome);
    var created = await insert.ExecuteNonQueryAsync(ct) == 1;
    // Charge exists durably even if the client times out before receiving the response.
    if (created && behavior == "recover") return Results.StatusCode(503);
    if (created && behavior == "slow") await Task.Delay(TimeSpan.FromSeconds(4), ct);

    await using var read = source.CreateCommand("""
        SELECT amount, event_id, event_type, delivered FROM simulator.charges WHERE order_id = $1
        """);
    read.Parameters.AddWithValue(charge.OrderId);
    Guid eventId;
    string eventType;
    await using (var reader = await read.ExecuteReaderAsync(ct))
    {
        await reader.ReadAsync(ct);
        if (reader.GetDecimal(0) != charge.Amount) return Results.Conflict();
        if (reader.GetBoolean(3)) return Results.Ok();
        eventId = reader.GetGuid(1);
        eventType = reader.GetString(2);
    }

    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { eventId, orderId = charge.OrderId, type = eventType, sequence = 1 });
    using var req = new HttpRequestMessage(HttpMethod.Post, callback) { Content = new ByteArrayContent(bytes) };
    req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
    req.Headers.Add("X-Payment-Signature", Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), bytes)));
    req.Headers.TryAddWithoutValidation("X-Correlation-ID", ctx.Request.Headers["X-Correlation-ID"].ToString());
    using var client = clients.CreateClient("callback");
    using var response = await client.SendAsync(req, ct);
    if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
    await using var mark = source.CreateCommand("UPDATE simulator.charges SET delivered = true WHERE order_id = $1");
    mark.Parameters.AddWithValue(charge.OrderId);
    await mark.ExecuteNonQueryAsync(ct);
    return Results.Ok();
});
app.Run();

public sealed record Charge(Guid OrderId, decimal Amount, string Currency);
