using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;
using Sak.Collectors.Files;
using Sak.Collectors.Native;
using Sak.Collectors.Processes;
using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Collectors.Etw;

/// <summary>
/// Сборщик событий ядра через ETW: процессы, файлы и реестр (ТЗ, PRC-02…05, FS-01, SYS-01).
/// Требует прав администратора.
/// </summary>
/// <remarks>
/// <see cref="Run"/> блокирует вызывающий поток до <see cref="Stop"/>. События передаются
/// в <see cref="IEventSink"/> из этого же потока.
/// Сессия ETW с тем же именем, оставшаяся от аварийно завершённого запуска,
/// останавливается и создаётся заново при создании сборщика.
/// События собственного процесса не собираются, иначе вывод самого сборщика
/// порождал бы новые события.
/// </remarks>
public sealed partial class EtwKernelCollector : IDisposable
{
    public const string DefaultSessionName = "Sak-Kernel";

    private readonly IEventSink _sink;
    private readonly EtwCollectorOptions _options;
    private readonly TraceEventSession _session;
    private readonly ProcessTable _processes = new();
    private readonly EventCoalescer _coalescer;
    private readonly PendingFileOperations _pendingFiles = new(ttl: TimeSpan.FromSeconds(30));
    private readonly int _selfPid = Environment.ProcessId;
    private int _eventsLost;

    public EtwKernelCollector(IEventSink sink, string sessionName = DefaultSessionName, EtwCollectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionName);

        _sink = sink;
        _options = options ?? EtwCollectorOptions.Default;
        _coalescer = new EventCoalescer(_options.CoalesceWindow);
        _session = new TraceEventSession(sessionName, TraceEventSessionOptions.Create) { StopOnDispose = true };
    }

    /// <summary>Процесс запущен с правами администратора — без них ETW-сессия ядра недоступна.</summary>
    public static bool IsElevated => TraceEventSession.IsElevated() == true;

    public CollectorStats Stats { get; } = new();

    /// <summary>
    /// Число событий, потерянных ETW из-за переполнения буферов. После остановки сессии —
    /// последнее значение, снятое перед остановкой: у остановленной сессии счётчик недоступен.
    /// </summary>
    public int EventsLost
    {
        get
        {
            TryCaptureEventsLost();
            return Volatile.Read(ref _eventsLost);
        }
    }

    /// <summary>Таблица процессов. Читать только из потока обработки событий или после остановки.</summary>
    public ProcessTable Processes => _processes;

    /// <summary>Запускает сбор и блокирует поток до вызова <see cref="Stop"/>.</summary>
    public void Run()
    {
        var keywords = KernelTraceEventParser.Keywords.Process;
        if (_options.Files)
        {
            // FileIOInit — начало операций (открытие, запись, удаление), FileIO — их завершение
            // с кодом результата, DiskFileIO — имена файлов, открытых до начала наблюдения.
            keywords |= KernelTraceEventParser.Keywords.FileIOInit
                | KernelTraceEventParser.Keywords.FileIO
                | KernelTraceEventParser.Keywords.DiskFileIO;
        }

        if (_options.Registry)
        {
            keywords |= KernelTraceEventParser.Keywords.Registry;
        }

        _session.EnableKernelProvider(keywords);

        var kernel = _session.Source.Kernel;
        kernel.ProcessDCStart += data => OnProcessStart(data, alreadyRunning: true);
        kernel.ProcessStart += data => OnProcessStart(data, alreadyRunning: false);
        kernel.ProcessStop += OnProcessStop;

        if (_options.Files)
        {
            SubscribeFiles(kernel);
        }

        if (_options.Registry)
        {
            SubscribeRegistry(kernel);
        }

        _session.Source.Process();
    }

    /// <summary>Останавливает сбор; <see cref="Run"/> возвращает управление. Можно вызывать из любого потока.</summary>
    public void Stop()
    {
        TryCaptureEventsLost();
        _session.Stop(noThrow: true);
    }

    public void Dispose() => _session.Dispose();

    private void TryCaptureEventsLost()
    {
        try
        {
            Volatile.Write(ref _eventsLost, _session.EventsLost);
        }
        catch (COMException)
        {
            // Сессия уже остановлена — остаётся последнее снятое значение.
        }
    }

    /// <summary>
    /// Находит экземпляр процесса, которому принадлежит событие. События собственного процесса
    /// и процессов, неизвестных таблице, отбрасываются (с учётом в статистике).
    /// </summary>
    private bool TryResolveProcess(int pid, DateTime eventUtc, out ProcessKey key)
    {
        key = default;
        if (pid == _selfPid)
        {
            Stats.SelfEvent();
            return false;
        }

        if (!_processes.TryGetForEvent(pid, eventUtc, out var instance))
        {
            Stats.UnattributedEvent();
            return false;
        }

        key = instance.Key;
        return true;
    }

    private void OnProcessStart(ProcessTraceData data, bool alreadyRunning)
    {
        var pid = data.ProcessID;
        if (pid <= 0)
        {
            // PID 0 — процесс бездействия системы, у него нет исполняемого файла и времени создания.
            return;
        }

        var eventUtc = data.TimeStamp.ToUniversalTime();
        DateTime? kernelCreatedUtc = null;
        string? kernelImagePath = null;
        if (ProcessInfo.TryQuery(pid, out var createdUtc, out var imagePath))
        {
            kernelCreatedUtc = createdUtc;
            kernelImagePath = imagePath;
        }

        var creation = CreationTimeResolver.Resolve(eventUtc, kernelCreatedUtc, alreadyRunning);
        var fromKernel = creation.Source == CreationTimeSource.Kernel;
        Stats.CreationTime(fromKernel);
        if (fromKernel && !alreadyRunning)
        {
            Stats.StartSkew(creation.Utc - eventUtc);
        }

        // Если время ядра отвергнуто, путь получен от другого процесса с тем же PID.
        var path = (fromKernel ? kernelImagePath : null)
            ?? NullIfEmpty(data.KernelImageFileName)
            ?? NullIfEmpty(data.ImageFileName);

        var instance = _processes.OnStarted(pid, data.ParentID, creation.Utc, path, NullIfEmpty(data.CommandLine));
        Stats.ProcessStarted(alreadyRunning);
        _sink.Publish(new ProcessStartedEvent(eventUtc, instance, alreadyRunning));
    }

    private void OnProcessStop(ProcessTraceData data)
    {
        var eventUtc = data.TimeStamp.ToUniversalTime();
        var stopped = _processes.OnStopped(data.ProcessID, eventUtc, data.ExitStatus);
        Stats.ProcessStopped(known: stopped is not null);
        if (stopped is not null)
        {
            _sink.Publish(new ProcessStoppedEvent(eventUtc, stopped));
        }
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
