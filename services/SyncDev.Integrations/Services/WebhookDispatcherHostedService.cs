namespace SyncDev.Integrations.Services;

public sealed class WebhookDispatcherHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WebhookDispatcherHostedService> _logger;

    public WebhookDispatcherHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<WebhookDispatcherHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<WebhookService>();
                await svc.DispatchDueDeliveriesAsync(20, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WebhookLog.DispatchCycleFailed(_logger, ex);
            }

            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
