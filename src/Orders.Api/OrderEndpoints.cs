using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Orders.Api;

public static class OrderEndpoints
{
    public static void MapOrders(this WebApplication app)
    {
        app.MapPost("/orders", Create)
            .Produces(201).Produces(200).ProducesProblem(400).ProducesProblem(409)
            .WithSummary("Cria um pedido e agenda a cobrança")
            .WithDescription("Retorna Pending após persistir pedido e intenção de cobrança. Repetições com a mesma chave e conteúdo retornam o pedido existente.");
        app.MapGet("/orders/{id:guid}", async (Guid id, Store db, CancellationToken ct) =>
            await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, ct) is { } order
                ? Results.Ok(View(order)) : Results.NotFound());
        app.MapGet("/orders", List);
    }

    private static async Task<IResult> Create(CreateOrder request, HttpContext http, Store db, CancellationToken ct)
    {
        var keys = http.Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || keys[0] is not { Length: > 0 and <= 128 } key ||
            key.Any(c => c < '!' || c > '~'))
            return Results.Problem(statusCode: 400, detail: "Informe uma Idempotency-Key ASCII de atÃ© 128 caracteres.");

        if (OrderInput.Normalize(request) is not { } input)
            return Results.Problem(statusCode: 400, detail: "Verifique o e-mail, os itens e a soma do pedido.");

        var existing = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.IdempotencyKey == key, ct);
        if (existing is not null) return Replay(existing, input);

        var order = new Order
        {
            CustomerEmail = input.Email, Fingerprint = input.Fingerprint, IdempotencyKey = key,
            ItemsJson = JsonSerializer.Serialize(input.Items), Total = input.Total
        };
        db.Add(order);
        db.Add(new ChargeIntent { OrderId = order.Id, CorrelationId = http.TraceIdentifier });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (Store.IsDuplicate(ex, "uq_order_key"))
        {
            db.ChangeTracker.Clear();
            return Replay(await db.Orders.SingleAsync(o => o.IdempotencyKey == key, ct), input);
        }

        Telemetry.OrdersCreated.Add(1);
        return Results.Created($"/orders/{order.Id}", View(order));
    }

    private static IResult Replay(Order order, OrderInput input) =>
        order.Fingerprint == input.Fingerprint ? Results.Ok(View(order)) :
            Results.Problem(statusCode: 409, detail: "A chave jÃ¡ estÃ¡ associada a outro conteÃºdo.");

    private static async Task<IResult> List(int? page, int? pageSize, string? status, Store db, CancellationToken ct)
    {
        int number = page ?? 1, size = pageSize ?? 20;
        if (number is < 1 or > 1000000 || size is < 1 or > 100)
            return Results.Problem(statusCode: 400, detail: "PÃ¡gina ou tamanho fora do intervalo.");

        var query = db.Orders.AsNoTracking();
        if (status is not null)
        {
            if (!Enum.GetNames<OrderStatus>().Contains(status, StringComparer.OrdinalIgnoreCase))
                return Results.Problem(statusCode: 400, detail: "Status desconhecido.");

            var filter = Enum.Parse<OrderStatus>(status, true);
            query = query.Where(o => o.Status == filter);
        }

        var count = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(o => o.CreatedAt).ThenBy(o => o.Id)
            .Skip((number - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(new { page = number, pageSize = size, totalCount = count, items = rows.Select(View) });
    }

    private static object View(Order order) => new
    {
        order.Id, order.CustomerEmail, order.Total, order.Status, order.CreatedAt,
        Items = JsonSerializer.Deserialize<Item[]>(order.ItemsJson)
    };
}
