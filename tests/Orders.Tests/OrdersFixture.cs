using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Orders.Api;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace Orders.Tests;

public sealed class OrdersFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string schema = "test_" + Guid.NewGuid().ToString("N");
    private readonly string database = Environment.GetEnvironmentVariable("TEST_DATABASE")
        ?? throw new InvalidOperationException("Defina TEST_DATABASE para uma base PostgreSQL de teste.");
    public string Secret { get; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    public string Connection => new NpgsqlConnectionStringBuilder(database) { SearchPath = schema }.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseEnvironment("Testing").ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Orders"] = Connection, ["Payments:Secret"] = Secret

            })).ConfigureServices(services =>
            {
                var workers = services.Where(d => d.ServiceType == typeof(IHostedService) &&
                    (d.ImplementationType == typeof(ChargeWorker) || d.ImplementationType == typeof(OutboxWorker))).ToList();
                foreach (var worker in workers) services.Remove(worker);
            });

    public async Task InitializeAsync()
    {
        await using var conn = new NpgsqlConnection(database);
        await conn.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", conn);
        await create.ExecuteNonQueryAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        await using var conn = new NpgsqlConnection(database);
        await conn.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", conn);
        await drop.ExecuteNonQueryAsync();
    }
}

