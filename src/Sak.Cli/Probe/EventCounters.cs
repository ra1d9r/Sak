using Sak.Core.Events;

namespace Sak.Cli.Probe;

/// <summary>Вид события для счётчиков <c>--stats</c>.</summary>
internal enum EventKind
{
    ProcessStart,
    ProcessStop,
    FileCreate,
    FileWrite,
    FileRename,
    FileDelete,
    RegistrySetValue,
    RegistryDeleteValue,
    RegistryCreateKey,
    RegistryDeleteKey,
}

/// <summary>
/// Счётчики событий по видам. Пишутся из потока сборщика, читаются из любого потока.
/// </summary>
/// <remarks>
/// Процессы, работавшие до начала наблюдения (перечисление при старте), не считаются:
/// это не активность, а снимок, и в первую секунду их сотни.
/// </remarks>
internal sealed class EventCounters
{
    public static readonly int KindCount = Enum.GetValues<EventKind>().Length;

    private readonly long[] _counts = new long[KindCount];
    private long _shown;

    public void Count(SystemEvent systemEvent)
    {
        if (KindOf(systemEvent) is { } kind)
        {
            Interlocked.Increment(ref _counts[(int)kind]);
        }
    }

    /// <summary>Событие прошло отбор и выведено.</summary>
    public void Shown() => Interlocked.Increment(ref _shown);

    public long Get(EventKind kind) => Volatile.Read(ref _counts[(int)kind]);

    public long ShownTotal => Volatile.Read(ref _shown);

    internal static EventKind? KindOf(SystemEvent systemEvent) => systemEvent switch
    {
        ProcessStartedEvent { AlreadyRunning: true } => null,
        ProcessStartedEvent => EventKind.ProcessStart,
        ProcessStoppedEvent => EventKind.ProcessStop,
        FileEvent { Operation: FileOperation.Create } => EventKind.FileCreate,
        FileEvent { Operation: FileOperation.Write } => EventKind.FileWrite,
        FileEvent { Operation: FileOperation.Rename } => EventKind.FileRename,
        FileEvent { Operation: FileOperation.Delete } => EventKind.FileDelete,
        RegistryEvent { Operation: RegistryOperation.SetValue } => EventKind.RegistrySetValue,
        RegistryEvent { Operation: RegistryOperation.DeleteValue } => EventKind.RegistryDeleteValue,
        RegistryEvent { Operation: RegistryOperation.CreateKey } => EventKind.RegistryCreateKey,
        RegistryEvent { Operation: RegistryOperation.DeleteKey } => EventKind.RegistryDeleteKey,
        _ => null,
    };
}
