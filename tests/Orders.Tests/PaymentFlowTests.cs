using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Orders.Api;
using Xunit;

namespace Orders.Tests;

public sealed class PaymentFlowTests(OrdersFixture factory) : IClassFixture<OrdersFixture>
{
    private readonly HttpClient client = factory.CreateClient();

    private async Task<HttpResponseMessage> Create(string key, decimal price = 10)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/orders")
        {
            Content = JsonContent.Create(new CreateOrder("demo@example.test", price, [new("SKU", 1, price)]))
        };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> Confirm(Confirmation evt, bool valid = true)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(evt);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/payments") { Content = new ByteArrayContent(bytes) };
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(valid ? factory.Secret : "invalid"), bytes);
        request.Headers.Add("X-Payment-Signature", Convert.ToHexString(mac));
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Concurrent_posts_commit_one_order_and_one_charge_intent()
    {
        var key = Guid.NewGuid().ToString();
        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Create(key)));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode));
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadFromJsonAsync<JsonElement>()));
        var id = Assert.Single(bodies.Select(b => b.GetProperty("id").GetGuid()).Distinct());
        using var conflict = await Create(key, 11);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("application/problem+json", conflict.Content.Headers.ContentType?.MediaType);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        Assert.Equal(1, await db.Charges.CountAsync(c => c.OrderId == id));
    }

    [Fact]
    public async Task Signed_events_survive_duplicates_and_publish_a_single_notification()
    {
        using var created = await Create(Guid.NewGuid().ToString());
        var order = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = order.GetProperty("id").GetGuid();
        var paid = new Confirmation(Guid.NewGuid(), id, "payment.approved", 2);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Confirm(paid, false)).StatusCode);
        var events = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Confirm(paid)));
        Assert.All(events, r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        Assert.Equal(HttpStatusCode.NoContent, (await Confirm(paid with
            { EventId = Guid.NewGuid(), Type = "payment.failed", Sequence = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Confirm(paid with { Type = "payment.failed" })).StatusCode);

        var result = await client.GetFromJsonAsync<JsonElement>($"/orders/{id}");
        Assert.Equal("Paid", result.GetProperty("status").GetString());
        var list = await client.GetFromJsonAsync<JsonElement>("/orders?status=Paid&page=1&pageSize=1");
        Assert.Equal(id, list.GetProperty("items")[0].GetProperty("id").GetGuid());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        Assert.Equal(2, await db.Receipts.CountAsync(r => r.OrderId == id));
        var message = await db.Outbox.AsNoTracking().SingleAsync(m => m.OrderId == id);
        Assert.Null(message.PublishedAt);

        await using var listener = new NpgsqlConnection(factory.Connection);
        await listener.OpenAsync();
        await using var listen = new NpgsqlCommand("LISTEN order_paid", listener);
        await listen.ExecuteNonQueryAsync();
        bool observed = false;
        listener.Notification += (_, e) => observed |= e.Payload == message.Id.ToString();
        var publisher = scope.ServiceProvider.GetRequiredService<OutboxPublisher>();
        Assert.True(await publisher.RunOnce(default));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!observed) await listener.WaitAsync(timeout.Token);
        Assert.False(await publisher.RunOnce(default));
        Assert.NotNull((await db.Outbox.AsNoTracking().SingleAsync(m => m.Id == message.Id)).PublishedAt);
    }
}
