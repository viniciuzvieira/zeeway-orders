namespace Orders.Api;

public abstract class PollingWorker(IServiceScopeFactory scopes, ILogger log) : BackgroundService
{
    protected abstract Task<bool> Process(IServiceProvider services, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await Process(scope.ServiceProvider, stoppingToken)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Falha ao processar trabalho pendente"); }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }
}

public sealed class ChargeWorker(IServiceScopeFactory scopes, ILogger<ChargeWorker> log) : PollingWorker(scopes, log)
{
    protected override Task<bool> Process(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<PaymentDispatch>().RunOnce(ct);
}
public sealed class OutboxWorker(IServiceScopeFactory scopes, ILogger<OutboxWorker> log) : PollingWorker(scopes, log)
{
    protected override Task<bool> Process(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<OutboxPublisher>().RunOnce(ct);
}
