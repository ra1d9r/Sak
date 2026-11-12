namespace Sak.Collectors.Etw;

/// <summary>
/// Счётчики сборщика для диагностики и замеров (этапы 8 и 12).
/// Пишутся из потока обработки событий, читаются из любого потока.
/// </summary>
public sealed class CollectorStats
{
    private long _processesStarted;
    private long _processesStopped;
    private long _processesAlreadyRunning;
    private long _unknownStops;
    private long _creationTimeFromKernel;
    private long _creationTimeFromEvent;
    private long _startSkewTotalTicks;
    private long _startSkewSamples;
    private long _startSkewMaxTicks;
    private long _fileEvents;
    private long _registryEvents;
    private long _coalesced;
    private long _selfEvents;
    private long _unattributedEvents;
    private long _unnamedFileEvents;
    private long _unnamedResolved;
    private long _renamesWithNewName;
    private long _renamesWithoutNewName;
    private long _unnamedRegistryEvents;
    private long _registryKeyRundown;
    private long _ownProcesses;
    private long _ownFileFlushes;
    private long _unnormalizedPaths;
    private long _processesWithoutPath;

    /// <summary>Процессы, у которых известно только имя исполняемого файла, без пути.</summary>
    public long ProcessesWithoutPath => Volatile.Read(ref _processesWithoutPath);

    /// <summary>Процессы Sak, исключённые из наблюдения (ТЗ, FS-03).</summary>
    public long OwnProcesses => Volatile.Read(ref _ownProcesses);

    /// <summary>Отложенные записи процессом System в файлы Sak, отброшенные.</summary>
    public long OwnFileFlushes => Volatile.Read(ref _ownFileFlushes);

    /// <summary>Пути файлов, оставшиеся в виде ядра: том не подключён ни к букве, ни к папке.</summary>
    public long UnnormalizedPaths => Volatile.Read(ref _unnormalizedPaths);

    /// <summary>Имена ключей, полученные из перечисления KCB при начале наблюдения.</summary>
    public long RegistryKeyRundown => Volatile.Read(ref _registryKeyRundown);

    public long ProcessesStarted => Volatile.Read(ref _processesStarted);

    /// <summary>Переданные файловые события (после схлопывания повторов).</summary>
    public long FileEvents => Volatile.Read(ref _fileEvents);

    /// <summary>Переданные события реестра (после схлопывания повторов).</summary>
    public long RegistryEvents => Volatile.Read(ref _registryEvents);

    /// <summary>Повторы, отброшенные схлопыванием.</summary>
    public long CoalescedEvents => Volatile.Read(ref _coalesced);

    /// <summary>События процессов Sak, отброшенные.</summary>
    public long SelfEvents => Volatile.Read(ref _selfEvents);

    /// <summary>События процессов, которых нет в таблице: их не удалось привязать к экземпляру.</summary>
    public long UnattributedEvents => Volatile.Read(ref _unattributedEvents);

    /// <summary>Записи в файлы, имя которых ETW не сообщил.</summary>
    public long UnnamedFileEvents => Volatile.Read(ref _unnamedFileEvents);

    /// <summary>Записи без имени в событии, имя которых нашлось позже по FileKey.</summary>
    public long UnnamedFileEventsResolved => Volatile.Read(ref _unnamedResolved);

    /// <summary>Переименования, для которых пришло новое имя.</summary>
    public long RenamesWithNewName => Volatile.Read(ref _renamesWithNewName);

    /// <summary>Переименования без нового имени (событие имени не пришло за время ожидания).</summary>
    public long RenamesWithoutNewName => Volatile.Read(ref _renamesWithoutNewName);

    /// <summary>События реестра, имя ключа которых неизвестно (ключ открыт до начала наблюдения).</summary>
    public long UnnamedRegistryEvents => Volatile.Read(ref _unnamedRegistryEvents);

    public long ProcessesStopped => Volatile.Read(ref _processesStopped);

    /// <summary>Процессы, работавшие до начала наблюдения (rundown).</summary>
    public long ProcessesAlreadyRunning => Volatile.Read(ref _processesAlreadyRunning);

    /// <summary>Завершения процессов, запуск которых не наблюдался.</summary>
    public long UnknownStops => Volatile.Read(ref _unknownStops);

    /// <summary>Ключ построен по времени создания из ядра.</summary>
    public long CreationTimeFromKernel => Volatile.Read(ref _creationTimeFromKernel);

    /// <summary>Ключ построен по метке события: процесс недоступен или PID уже занят другим.</summary>
    public long CreationTimeFromEvent => Volatile.Read(ref _creationTimeFromEvent);

    /// <summary>Среднее расхождение метки события запуска и времени создания из ядра (решение D-004).</summary>
    public TimeSpan AverageStartSkew
    {
        get
        {
            var samples = Volatile.Read(ref _startSkewSamples);
            return samples == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(Volatile.Read(ref _startSkewTotalTicks) / samples);
        }
    }

    public TimeSpan MaxStartSkew => TimeSpan.FromTicks(Volatile.Read(ref _startSkewMaxTicks));

    internal void ProcessStarted(bool alreadyRunning) =>
        Interlocked.Increment(ref alreadyRunning ? ref _processesAlreadyRunning : ref _processesStarted);

    internal void ProcessStopped(bool known) =>
        Interlocked.Increment(ref known ? ref _processesStopped : ref _unknownStops);

    internal void CreationTime(bool fromKernel) =>
        Interlocked.Increment(ref fromKernel ? ref _creationTimeFromKernel : ref _creationTimeFromEvent);

    internal void FileEvent() => Interlocked.Increment(ref _fileEvents);

    internal void RegistryEvent() => Interlocked.Increment(ref _registryEvents);

    internal void Coalesced() => Interlocked.Increment(ref _coalesced);

    internal void SelfEvent() => Interlocked.Increment(ref _selfEvents);

    internal void UnattributedEvent() => Interlocked.Increment(ref _unattributedEvents);

    internal void UnnamedFileEvent() => Interlocked.Increment(ref _unnamedFileEvents);

    internal void UnnamedFileEventResolved() => Interlocked.Increment(ref _unnamedResolved);

    internal void RenameWithNewName() => Interlocked.Increment(ref _renamesWithNewName);

    internal void RenameWithoutNewName() => Interlocked.Increment(ref _renamesWithoutNewName);

    internal void UnnamedRegistryEvent() => Interlocked.Increment(ref _unnamedRegistryEvents);

    internal void RegistryKeyFromRundown() => Interlocked.Increment(ref _registryKeyRundown);

    internal void OwnProcess() => Interlocked.Increment(ref _ownProcesses);

    internal void OwnFileFlush() => Interlocked.Increment(ref _ownFileFlushes);

    internal void UnnormalizedPath() => Interlocked.Increment(ref _unnormalizedPaths);

    internal void ProcessWithoutPath() => Interlocked.Increment(ref _processesWithoutPath);

    internal void StartSkew(TimeSpan skew)
    {
        var ticks = skew.Duration().Ticks;
        Interlocked.Add(ref _startSkewTotalTicks, ticks);
        Interlocked.Increment(ref _startSkewSamples);

        var max = Volatile.Read(ref _startSkewMaxTicks);
        while (ticks > max)
        {
            var seen = Interlocked.CompareExchange(ref _startSkewMaxTicks, ticks, max);
            if (seen == max)
            {
                break;
            }

            max = seen;
        }
    }
}
