using System.Reflection;
using System.Text.Json;
using Sak.Core.Ipc;
using Sak.Storage;

namespace Sak.Service;

/// <summary>
/// Работа службы: база, восстановление после сбоя, наблюдение по режиму, канал команд.
/// </summary>
internal sealed partial class Worker(ILoggerFactory loggers, ILogger<Worker> logger) : BackgroundService
{
    private static readonly string Version =
        typeof(Worker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";

    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private ServiceConfig _config = null!;
    private SakDatabase _database = null!;
    private EventWriter _writer = null!;
    private MonitoringController _monitoring = null!;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _config = ServiceConfig.Load();
        SecureDirectory.Ensure(ServiceConfig.DataDirectory);
        _database = SakDatabase.Open(ServiceConfig.DatabasePath);
        if (_database.LastBackupPath is { } backup)
        {
            LogBackup(logger, backup);
        }

        // п. 4.4: после сбоя незавершённые сессии — прерванные, открытые периоды закрываются.
        var interrupted = new SessionStore(_database).MarkInterrupted(DateTime.UtcNow);
        var abandoned = new MonitoringPeriods(_database).CloseAbandoned();
        LogStarted(logger, Version, ServiceConfig.DatabasePath, interrupted, abandoned);

        _writer = new EventWriter(_database, onError: e => LogWriteFailed(logger, e));
        _monitoring = new MonitoringController(_writer, new MonitoringPeriods(_database), loggers.CreateLogger<MonitoringController>());
        _monitoring.SetMode(_config.Mode);

        var pipe = new PipeServer(HandleAsync, _config.OwnerSid, loggers.CreateLogger<PipeServer>());
        try
        {
            await pipe.RunAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Штатная остановка.
        }
        finally
        {
            _monitoring.Shutdown("остановка службы");
            await _writer.DisposeAsync().ConfigureAwait(false);
            LogStopped(logger, _writer.Written, _writer.Dropped);
        }
    }

    private Task<ServiceResponse> HandleAsync(ServiceRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(request.Command switch
        {
            "status" => ServiceResponse.Success(Status()),
            "monitor" => Monitor(Args<MonitorArgs>(request)),
            _ => ServiceResponse.Failure($"Неизвестная команда «{request.Command}»."),
        });

    private ServiceStatus Status() => new(
        Version,
        _startedUtc,
        _monitoring.Mode,
        _monitoring.Paused,
        _monitoring.Collecting,
        _monitoring.ActiveSessions,
        _monitoring.CollectingSinceUtc,
        _writer.Written,
        _writer.Dropped,
        _monitoring.EventsLost,
        ServiceConfig.DatabasePath);

    private ServiceResponse Monitor(MonitorArgs args)
    {
        switch (args.Action)
        {
            case "continuous" or "sessions":
                var mode = args.Action == "continuous" ? MonitoringMode.Continuous : MonitoringMode.Sessions;
                _monitoring.SetMode(mode);
                _config = _config with { Mode = mode };
                _config.Save();
                break;
            case "pause":
                _monitoring.Pause();
                break;
            case "resume":
                _monitoring.Resume();
                break;
            default:
                return ServiceResponse.Failure($"Неизвестное действие «{args.Action}»: continuous, sessions, pause, resume.");
        }

        return ServiceResponse.Success(Status());
    }

    private static T Args<T>(ServiceRequest request) =>
        request.Args is { } args && args.Deserialize<T>(ServiceProtocol.Json) is { } value
            ? value
            : throw new InvalidDataException($"У команды «{request.Command}» нет аргументов.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Служба Sak {Version} запущена; база {Database}; прервано сессий: {Interrupted}, закрыто периодов после сбоя: {Abandoned}")]
    private static partial void LogStarted(ILogger logger, string version, string database, int interrupted, int abandoned);

    [LoggerMessage(Level = LogLevel.Information, Message = "Служба Sak остановлена; записано событий: {Written}, отброшено: {Dropped}")]
    private static partial void LogStopped(ILogger logger, long written, long dropped);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Перед миграцией схемы сделана резервная копия базы: {Backup}")]
    private static partial void LogBackup(ILogger logger, string backup);

    [LoggerMessage(Level = LogLevel.Error, Message = "Ошибка записи пакета событий")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception);
}
