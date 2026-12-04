namespace PhotoViewer.Services;

internal sealed class BatchImportWorker(IServiceScopeFactory scopes, ILogger<BatchImportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var uploads = scope.ServiceProvider.GetRequiredService<BatchUploads>();
                await uploads.ProcessQueuedAsync(stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogError(error, "Unable to process the staged import queue.");
            }
        }
    }
}
