using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Orders.Api;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddKeyPerFile("/run/orders-config", optional: true);
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 128 * 1024);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.OpenApiInfo
    {
        Title = "Zeeway Orders", Version = "v1",
        Description = "Pedidos com pagamento assíncrono. A criação retorna Pending e a confirmação chega por webhook assinado."
    });
    options.OperationFilter<SwaggerHeaders>();
});
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["correlationId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);
builder.Services.AddDbContext<Store>(opts => opts.UseNpgsql(builder.Configuration.GetConnectionString("Orders")));
builder.Services.AddHealthChecks().AddCheck<DatabaseHealth>("postgres");
builder.Services.AddScoped<PaymentDispatch>();
builder.Services.AddScoped<OutboxPublisher>();
builder.Services.AddHostedService<ChargeWorker>();
builder.Services.AddHostedService<OutboxWorker>();
builder.Services.AddHttpClient("gateway", c =>
    c.BaseAddress = new Uri(builder.Configuration["Payments:GatewayUrl"] ?? "http://gateway:8080/"))
    .AddStandardResilienceHandler(options =>
    {
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(10);
        options.Retry.MaxRetryAttempts = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(200);
        options.Retry.BackoffType = Polly.DelayBackoffType.Exponential;
        options.Retry.UseJitter = true;
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(20);
        options.CircuitBreaker.MinimumThroughput = 5;
        options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(10);
    });
var export = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
builder.Services.AddOpenTelemetry().ConfigureResource(r => r.AddService("orders-api"))
    .WithTracing(t =>
    {
        t.AddSource(Telemetry.Name).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation();
        if (export) t.AddOtlpExporter();
    })
    .WithMetrics(m =>
    {
        m.AddMeter(Telemetry.Name).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation();
        if (export) m.AddOtlpExporter();
    });

var app = builder.Build();
if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Orders")) ||
    app.Configuration["Payments:Secret"] is not { Length: >= 32 })
    throw new InvalidOperationException("Configure ConnectionStrings:Orders e Payments:Secret (mÃ­nimo 32 caracteres).");

await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<Store>().Database.MigrateAsync();

app.Use(async (http, next) =>
{
    var value = http.Request.Headers["X-Correlation-ID"].ToString();
    if (value.Length is > 0 and <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
        http.TraceIdentifier = value;
    http.Response.Headers["X-Correlation-ID"] = http.TraceIdentifier;
    using var scope = app.Logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = http.TraceIdentifier });
    await next();
});
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSwagger();
app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v1/swagger.json", "Zeeway Orders v1"));
app.MapOrders();
app.MapPost("/webhooks/payments", PaymentWebhook.Receive)
    .Accepts<Confirmation>("application/json")
    .Produces(204).ProducesProblem(400).ProducesProblem(401).ProducesProblem(404)
    .ProducesProblem(409).ProducesProblem(503)
    .WithSummary("Recebe uma confirmação assinada do gateway")
    .WithDescription("X-Payment-Signature contém HMAC-SHA256 hexadecimal sobre os bytes exatos do corpo, com o segredo em UTF-8. Eventos repetidos retornam 204. O primeiro estado terminal aceito vence. eventId e orderId devem ser UUIDs, sequence deve ser positiva e type aceita payment.approved ou payment.failed. Use o mesmo eventId nos reenvios.");
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready");
app.Run();

public partial class Program;

public sealed class DatabaseHealth(Store db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct) =>
        await db.Database.CanConnectAsync(ct) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
}


