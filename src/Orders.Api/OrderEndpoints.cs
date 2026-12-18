using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Orders.Api;

public static class OrderEndpoints
{
    public static void MapOrders(this WebApplication app)
    {
        app.MapPost("/orders", Create)
            .Produces<OrderResponse>(201).Produces<OrderResponse>(200).ProducesProblem(400).ProducesProblem(409)
            .WithSummary("Cria um pedido e agenda a cobrança")
            .WithDescription("Retorna Pending após persistir pedido e intenção de cobrança. Repetições com a mesma chave e conteúdo retornam o pedido existente.");
        app.MapGet("/orders/{id:guid}", async (Guid id, Store db, CancellationToken ct) =>
            await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, ct) is { } order
                ? Results.Ok(View(order)) : Results.NotFound())
            .Produces<OrderResponse>().ProducesProblem(404)
            .WithSummary("Consulta o pedido pelo ID")
            .WithDescription("Retorna itens, valor em BRL, e-mail, criação UTC e estado atual. Pending aguarda confirmação, Paid e Failed são terminais.");
        app.MapGet("/orders", List)
            .Produces<OrderPage>().ProducesProblem(400)
            .WithSummary("Lista pedidos com paginação e filtro por estado")
            .WithDescription("page começa em 1 e aceita até 1000000. pageSize usa 20 por padrão e aceita de 1 a 100. status aceita Pending, Paid ou Failed, sem diferenciar maiúsculas. Ordena por criação decrescente e ID. Uma página vazia retorna 200.");
    }

    private static async Task<IResult> Create(CreateOrder request, HttpContext http, Store db, CancellationToken ct)
    {
        var keys = http.Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || keys[0] is not { Length: > 0 and <= 128 } key ||
            key.Any(c => c < '!' || c > '~'))
            return Results.Problem(statusCode: 400, detail: "Informe uma Idempotency-Key ASCII de até 128 caracteres.");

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
            Results.Problem(statusCode: 409, detail: "A chave já estÃ¡ associada a outro conteúdo.");

    private static async Task<IResult> List(int? page, int? pageSize, string? status, Store db, CancellationToken ct)
    {
        int number = page ?? 1, size = pageSize ?? 20;
        if (number is < 1 or > 1000000 || size is < 1 or > 100)
            return Results.Problem(statusCode: 400, detail: "Página ou tamanho fora do intervalo.");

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
        return Results.Ok(new OrderPage(number, size, count, rows.Select(View).ToArray()));
    }

    private static OrderResponse View(Order order) => new(
        order.Id, order.CustomerEmail, order.Total, order.Status, order.CreatedAt,
        JsonSerializer.Deserialize<Item[]>(order.ItemsJson)!);
}

public sealed record OrderResponse(Guid Id, string CustomerEmail, decimal Total,
    OrderStatus Status, DateTimeOffset CreatedAt, Item[] Items);
public sealed record OrderPage(int Page, int PageSize, int TotalCount, OrderResponse[] Items);
