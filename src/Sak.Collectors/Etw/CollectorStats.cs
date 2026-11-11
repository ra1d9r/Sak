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

    public long ProcessesStarted => Volatile.Read(ref _processesStarted);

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
