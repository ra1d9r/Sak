using Sak.Collectors.Etw;
using Sak.Core.Events;
using Sak.Core.Ipc;
using Sak.Storage;

namespace Sak.Service;

/// <summary>
/// Включает и выключает сбор ETW по режиму (MOD-01…03) и ведёт периоды наблюдения (FS-05).
/// </summary>
/// <remarks>
/// Сбор идёт, если нет паузы и включено постоянное наблюдение или идёт хотя бы одна сессия.
/// Без сбора служба не держит ETW-сессию — это режим покоя (п. 4.5). Потокобезопасен.
/// </remarks>
internal sealed partial class MonitoringController(
    IEventSink sink,
    EtwCollectorOptions options,
    MonitoringPeriods periods,
    ILogger<MonitoringController> logger) : IDisposable
{
    public const string SessionName = "Sak-Service";

    private readonly Lock _gate = new();
    private EtwKernelCollector? _collector;
    private Thread? _thread;
    private long _periodId;
    private string? _periodMode;
    private int _activeSessions;

    /// <summary>Сбор начинается (вызывается до запуска сборщика).</summary>
    public event Action? Starting;

    public MonitoringMode Mode { get; private set; } = MonitoringMode.Sessions;

    public bool Paused { get; private set; }

    public DateTime? CollectingSinceUtc { get; private set; }

    public bool Collecting
    {
        get
        {
            lock (_gate)
            {
                return _collector is not null;
            }
        }
    }

    public int ActiveSessions => Volatile.Read(ref _activeSessions);

    /// <summary>Потеряно событий ETW в текущем периоде.</summary>
    public long EventsLost
    {
        get
        {
            lock (_gate)
            {
                return _collector?.EventsLost ?? 0;
            }
        }
    }

    /// <summary>Сборщик, пока идёт сбор: процессы и подписка на события (этапы 16–17).</summary>
    public EtwKernelCollector? Collector
    {
        get
        {
            lock (_gate)
            {
                return _collector;
            }
        }
    }

    public void SetMode(MonitoringMode mode) => Change(() => Mode = mode);

    public void Pause() => Change(() => Paused = true);

    public void Resume() => Change(() => Paused = false);

    public void SetActiveSessions(int count) => Change(() => Volatile.Write(ref _activeSessions, count));

    /// <summary>Остановка службы: сбор останавливается, период закрывается.</summary>
    public void Shutdown(string reason)
    {
        lock (_gate)
        {
            StopCollector(reason);
        }
    }

    public void Dispose() => Shutdown("остановка службы");

    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            var mode = Mode == MonitoringMode.Continuous ? "постоянное" : "сессии";
            var wanted = !Paused && (Mode == MonitoringMode.Continuous || _activeSessions > 0);
            if (!wanted)
            {
                StopCollector(Paused ? "пауза" : "нет сессий");
                return;
            }

            if (_collector is null)
            {
                StartCollector(mode);
            }
            else if (_periodMode != mode)
            {
                // Сбор продолжается, но режим другой — новый период.
                var now = DateTime.UtcNow;
                periods.End(_periodId, now, "смена режима", _collector.EventsLost);
                _periodId = periods.Start(mode, now);
                _periodMode = mode;
            }
        }
    }

    private void StartCollector(string mode)
    {
        Starting?.Invoke();
        var collector = new EtwKernelCollector(sink, SessionName, options);
        var thread = new Thread(() => RunCollector(collector)) { Name = "Sak ETW", IsBackground = true };
        _collector = collector;
        _thread = thread;
        CollectingSinceUtc = DateTime.UtcNow;
        _periodId = periods.Start(mode, CollectingSinceUtc.Value);
        _periodMode = mode;
        thread.Start();
        LogStarted(logger, mode);
    }

    private void StopCollector(string reason)
    {
        if (_collector is not { } collector)
        {
            return;
        }

        collector.Stop();
        if (_thread is { } thread && !thread.Join(TimeSpan.FromSeconds(10)))
        {
            LogStuck(logger);
        }

        var lost = collector.EventsLost;
        collector.Dispose();
        periods.End(_periodId, DateTime.UtcNow, reason, lost);
        _collector = null;
        _thread = null;
        _periodMode = null;
        CollectingSinceUtc = null;
        LogStopped(logger, reason, lost);
    }

    private void RunCollector(EtwKernelCollector collector)
    {
        try
        {
            collector.Run();
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // п. 4.4: сбой сборщика не роняет службу.
            LogFailed(logger, e);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Наблюдение начато, режим: {Mode}")]
    private static partial void LogStarted(ILogger logger, string mode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Наблюдение остановлено: {Reason}, потеряно событий ETW: {Lost}")]
    private static partial void LogStopped(ILogger logger, string reason, long lost);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Поток сбора событий не остановился за 10 с")]
    private static partial void LogStuck(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Сбор событий прерван ошибкой")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
