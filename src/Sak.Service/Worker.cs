namespace Sak.Service;

/// <summary>
/// Заготовка фоновой работы службы. На неделе 2 здесь появятся ETW-сессия,
/// запись в SQLite и сервер named pipes.
/// </summary>
internal sealed partial class Worker(ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(logger);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Штатная остановка службы.
        }

        LogStopped(logger);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Служба Sak запущена")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Служба Sak остановлена")]
    private static partial void LogStopped(ILogger logger);
}
