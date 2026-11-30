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
    private SessionRouter _router = null!;
    private SessionStore _sessions = null!;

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
        _sessions = new SessionStore(_database);
        var interrupted = _sessions.MarkInterrupted(DateTime.UtcNow);
        var abandoned = new MonitoringPeriods(_database).CloseAbandoned();
        LogStarted(logger, Version, ServiceConfig.DatabasePath, interrupted, abandoned);

        _writer = new EventWriter(_database, onError: e => LogWriteFailed(logger, e), noisy: new Core.Correlation.NoisyFolders(_config.NoisyFolders));
        // HKCU и профиль — владельца, а не SYSTEM, от имени которой работает служба.
        var owner = string.IsNullOrEmpty(_config.OwnerSid) ? null : _config.OwnerSid;
        _router = new SessionRouter(
            _writer,
            _sessions,
            () => _monitoring.Mode == MonitoringMode.Continuous,
            loggers.CreateLogger<SessionRouter>(),
            () => Collectors.SystemState.SystemStateReader.Read(owner),
            new SystemChangeStore(_database));
        _monitoring = new MonitoringController(
            _router,
            new Collectors.Etw.EtwCollectorOptions { CurrentUserSid = owner },
            new MonitoringPeriods(_database),
            loggers.CreateLogger<MonitoringController>());
        _router.ActiveChanged += _monitoring.SetActiveSessions;
        _monitoring.Starting += _router.ClearLive;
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
            _router.InterruptAll(DateTime.UtcNow);
            await _writer.DisposeAsync().ConfigureAwait(false);
            LogStopped(logger, _writer.Written, _writer.Dropped);
        }
    }

    private async Task<ServiceResponse> HandleAsync(ServiceRequest request, CancellationToken cancellationToken) => request.Command switch
    {
        "status" => ServiceResponse.Success(Status()),
        "monitor" => Monitor(Args<MonitorArgs>(request)),
        "session.start" => await StartSessionAsync(Args<SessionStartArgs>(request)).ConfigureAwait(false),
        "session.report" => new SessionReports(_database).Build(Args<SessionIdArgs>(request).Id) is { } report
            ? ServiceResponse.Success(report)
            : ServiceResponse.Failure("Сессия не найдена."),
        "intent.add" => AddIntent(Args<IntentArgs>(request)),
        "alerts.active" => ServiceResponse.Success(ActiveAlerts()),
        "session.get" => GetSession(Args<SessionIdArgs>(request).Id),
        "processes" => ServiceResponse.Success(new ProcessList(_monitoring.Collecting, _monitoring.Collecting ? _router.LiveProcesses() : [])),
        "catalog.store" => ServiceResponse.Success(new CatalogStore(_database).Apply(Args<CatalogStoreArgs>(request).Apps, DateTime.UtcNow)),
        "periods.list" => ServiceResponse.Success(new MonitoringPeriods(_database).List(Args<PeriodsArgs>(request).FromUtc)
            .Select(p => new PeriodInfo(p.Mode, p.StartedUtc, p.EndedUtc, p.EndReason, p.EventsLost)).ToList()),
        "sessions.list" => ServiceResponse.Success(_sessions.List(200).Select(Info).ToList()),
        _ => ServiceResponse.Failure($"Неизвестная команда «{request.Command}»."),
    };

    /// <summary>
    /// Начинает сессию и отвечает, когда сбор уже идёт: только после ответа клиент
    /// продолжит приостановленный корневой процесс (AGT-01).
    /// </summary>
    private async Task<ServiceResponse> StartSessionAsync(SessionStartArgs args)
    {
        if (_monitoring.Paused)
        {
            return ServiceResponse.Failure("Наблюдение на паузе: сессия не будет записана. Продолжите: sak monitor resume.");
        }

        var session = _router.Start(args, DateTime.UtcNow);
        if (_monitoring.Collector is not { } collector
            || await Task.WhenAny(collector.Ready, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false) != collector.Ready)
        {
            return ServiceResponse.Failure("Сбор событий не начался за 10 с.");
        }

        return ServiceResponse.Success(session);
    }

    /// <summary>Срабатывания правил в идущих сессиях — для уведомлений окна (AGT-06).</summary>
    private List<SessionAlerts> ActiveAlerts()
    {
        var reports = new SessionReports(_database);
        var result = new List<SessionAlerts>();
        foreach (var id in _router.ActiveIds())
        {
            if (reports.Build(id) is { Alerts.Count: > 0 } report)
            {
                result.Add(new SessionAlerts(id, report.Session.Command, report.Alerts));
            }
        }

        return result;
    }

    private ServiceResponse AddIntent(IntentArgs intent)
    {
        var session = _router.SessionOf(intent.Ancestors, intent.WorkingDirectory);
        new IntentStore(_database).Add(intent, session);
        return ServiceResponse.Success(new IntentResult(session));
    }

    private ServiceResponse GetSession(Guid id) =>
        _sessions.Get(id) is { } session ? ServiceResponse.Success(Info(session)) : ServiceResponse.Failure($"Сессии {id} нет.");

    private SessionInfo Info(Core.Sessions.Session session)
    {
        var counts = _sessions.Count(session.Id);
        return new SessionInfo(session, counts.Processes, counts.FileEvents, counts.RegistryEvents);
    }

    private ServiceStatus Status() => new(
        Version,
        _startedUtc,
        _monitoring.Mode,
        _monitoring.Paused,
        _monitoring.Collecting,
        _router.Active,
        _monitoring.CollectingSinceUtc,
        _writer.Written,
        _writer.Dropped,
        _monitoring.EventsLost,
        ServiceConfig.DatabasePath,
        DatabaseBytes());

    /// <summary>Размер базы с журналом WAL (UI-01: сведения о хранилище).</summary>
    private static long DatabaseBytes() =>
        Size(ServiceConfig.DatabasePath) + Size(ServiceConfig.DatabasePath + "-wal");

    private static long Size(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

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
