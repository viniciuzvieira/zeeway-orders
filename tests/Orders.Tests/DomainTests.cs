using Orders.Api;
using Xunit;

namespace Orders.Tests;

public class DomainTests
{
    [Theory]
    [InlineData(OrderStatus.Paid, OrderStatus.Failed)]
    [InlineData(OrderStatus.Failed, OrderStatus.Paid)]
    public void First_terminal_outcome_wins(OrderStatus first, OrderStatus later)
    {
        var order = new Order { CustomerEmail = "demo@example.test", ItemsJson = "[]", IdempotencyKey = "abc", Fingerprint = "fp" };
        var initial = order.Version;
        Assert.False(order.Apply(first, 0));
        Assert.True(order.Apply(first, 2));
        Assert.NotEqual(initial, order.Version);
        var final = order.Version;
        Assert.False(order.Apply(later, 1));
        Assert.False(order.Apply(later, 3));
        Assert.Equal(first, order.Status);
        Assert.Equal(final, order.Version);
    }

    [Fact]
    public void Fingerprint_ignores_item_order_and_decimal_scale_but_detects_changes()
    {
        var first = new CreateOrder("demo@example.test", 6, [new("A", 1, 2.00m), new("B", 1, 4)]);
        var retry = first with { Items = [new("B", 1, 4.0m), new("A", 1, 2)] };
        Assert.Equal(OrderInput.Normalize(first)!.Fingerprint, OrderInput.Normalize(retry)!.Fingerprint);
        Assert.NotEqual(OrderInput.Normalize(first)!.Fingerprint,
            OrderInput.Normalize(first with { CustomerEmail = "other@example.test" })!.Fingerprint);
        Assert.Null(OrderInput.Normalize(first with { Total = 5 }));
    }
}
