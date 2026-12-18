using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Polly.CircuitBreaker;
using Xunit;

namespace Orders.Tests;

public sealed class GatewayResilienceTests(OrdersFixture fixture) : IClassFixture<OrdersFixture>
{
    [Fact]
    public async Task Attempt_timeout_retries_with_the_original_charge_identity()
    {
        var identities = new List<string>();
        var handler = new Stub(async (request, ct) =>
        {
            identities.Add(request.Headers.GetValues("Idempotency-Key").Single());
            if (identities.Count == 1) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await using var host = fixture.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddHttpClient("gateway").ConfigurePrimaryHttpMessageHandler(() => handler)));
        using var gateway = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("gateway");
        var key = Guid.NewGuid().ToString();
        using var charge = new HttpRequestMessage(HttpMethod.Post, "charges");
        charge.Headers.Add("Idempotency-Key", key);
        using var response = await gateway.SendAsync(charge);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { key, key }, identities);
    }

    [Fact]
    public async Task Repeated_service_failures_open_the_circuit_and_stop_network_attempts()
    {
        var sends = 0;
        var handler = new Stub((_, _) =>
        {
            Interlocked.Increment(ref sends);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        await using var host = fixture.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddHttpClient("gateway").ConfigurePrimaryHttpMessageHandler(() => handler)));
        using var gateway = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("gateway");
        using var first = await gateway.PostAsync("charges", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(3, sends);
        await Assert.ThrowsAnyAsync<BrokenCircuitException>(() => gateway.PostAsync("charges", null));
        var before = sends;
        await Assert.ThrowsAnyAsync<BrokenCircuitException>(() => gateway.PostAsync("charges", null));
        Assert.Equal(before, sends);
    }

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            respond(request, ct);
    }
}
