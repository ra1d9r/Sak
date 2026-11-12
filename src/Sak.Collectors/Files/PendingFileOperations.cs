using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Collectors.Files;

/// <summary>
/// Файловые операции, ожидающие события завершения (OperationEnd) с тем же IrpPtr.
/// </summary>
/// <remarks>
/// ETW шлёт одинаковое событие и на создание файла, и на любое его открытие. Создан ли файл
/// на самом деле, видно только в событии завершения операции: там код результата и
/// IO_STATUS_BLOCK.Information. Операции без завершения (потерянные события) удаляются
/// по истечении <see cref="Ttl"/>.
/// Не потокобезопасен: рассчитан на один поток обработки событий.
/// </remarks>
internal sealed class PendingFileOperations(TimeSpan ttl, int purgeThreshold = 10_000)
{
    private readonly Dictionary<ulong, PendingFileOperation> _pending = [];

    public TimeSpan Ttl { get; } = ttl;

    public int Count => _pending.Count;

    public void Add(ulong irp, PendingFileOperation operation, DateTime nowUtc)
    {
        if (_pending.Count >= purgeThreshold)
        {
            Purge(nowUtc);
        }

        _pending[irp] = operation;
    }

    public bool TryComplete(ulong irp, out PendingFileOperation operation) =>
        _pending.Remove(irp, out operation);

    /// <summary>Удаляет операции старше <see cref="Ttl"/>. Возвращает число удалённых.</summary>
    public int Purge(DateTime nowUtc)
    {
        var expired = _pending.Where(p => nowUtc - p.Value.TimestampUtc > Ttl).Select(p => p.Key).ToList();
        foreach (var irp in expired)
        {
            _pending.Remove(irp);
        }

        return expired.Count;
    }

    /// <summary>
    /// Результат открытия по IO_STATUS_BLOCK.Information:
    /// FILE_CREATED → создание; FILE_OVERWRITTEN, FILE_SUPERSEDED → перезапись;
    /// FILE_OPENED и прочее → файл уже был, событие не нужно.
    /// </summary>
    public static FileOperation? ResolveCreateResult(ulong ioInformation) => ioInformation switch
    {
        FileCreated => FileOperation.Create,
        FileOverwritten or FileSuperseded => FileOperation.Write,
        _ => null,
    };

    private const ulong FileSuperseded = 0;
    private const ulong FileCreated = 2;
    private const ulong FileOverwritten = 3;
}

internal readonly record struct PendingFileOperation(
    PendingFileOperationKind Kind,
    ProcessKey Process,
    string Path,
    DateTime TimestampUtc,
    bool IsDirectory = false,
    ulong FileKey = 0);

internal enum PendingFileOperationKind
{
    Create,
    Delete,
    Rename,
}
