using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;

namespace Orders.Api;

public enum OrderStatus { Pending, Paid, Failed }
public sealed record Item(string Sku, int Quantity, decimal UnitPrice);
public sealed record CreateOrder(string CustomerEmail, decimal Total, Item[] Items);
public sealed record Confirmation(Guid EventId, Guid OrderId, string Type, long Sequence);

public sealed record OrderInput(string Email, decimal Total, Item[] Items, string Fingerprint)
{
    public static OrderInput? Normalize(CreateOrder request)
    {
        var email = request.CustomerEmail?.Trim();
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 ||
            !new EmailAddressAttribute().IsValid(email) || request.Items is not { Length: > 0 and <= 100 })
            return null;

        var items = new List<Item>();
        foreach (var item in request.Items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Sku) || item.Sku.Trim().Length > 64 ||
                item.Quantity is < 1 or > 10000 || item.UnitPrice is <= 0 or > 1000000 ||
                decimal.Round(item.UnitPrice, 2) != item.UnitPrice)
                return null;

            items.Add(item with { Sku = item.Sku.Trim() });
        }

        var sorted = items.OrderBy(i => i.Sku, StringComparer.Ordinal).ToArray();
        if (sorted.Select(i => i.Sku).Distinct(StringComparer.Ordinal).Count() != sorted.Length ||
            sorted.Sum(i => i.Quantity * i.UnitPrice) != request.Total)
            return null;

        // Integer minor units give 10.0 and 10.00 the same identity.
        var canonical = new { email, items = sorted.Select(i => new { i.Sku, i.Quantity, cents = (long)(100 * i.UnitPrice) }) };
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical)));
        return new(email, request.Total, sorted, fingerprint);
    }
}

public sealed class Order
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string CustomerEmail { get; init; }
    public required string IdempotencyKey { get; init; }
    public required string Fingerprint { get; init; }
    public required string ItemsJson { get; init; }
    public decimal Total { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public OrderStatus Status { get; private set; }
    public long Sequence { get; private set; }
    public Guid Version { get; private set; } = Guid.NewGuid();

    public bool Apply(OrderStatus target, long sequence)
    {
        if (Status != OrderStatus.Pending || target is not (OrderStatus.Paid or OrderStatus.Failed) || sequence <= Sequence)
            return false;

        Status = target;
        Sequence = sequence;
        Version = Guid.NewGuid();
        return true;
    }
}
