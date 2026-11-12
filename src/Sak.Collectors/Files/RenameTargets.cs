using Sak.Core.Processes;

namespace Sak.Collectors.Files;

/// <summary>
/// Новое имя файла при переименовании.
/// </summary>
/// <remarks>
/// <para>
/// Событие переименования ядерного провайдера несёт только старое имя. Новое приходит отдельно:
/// после переименования ядро пишет событие имени (FileIo/FileCreate, opcode 32) с тем же
/// FileKey и новым путём. Оно может прийти и раньше, и позже завершения операции: события
/// разных ядер процессора доставляются разными буферами.
/// </para>
/// <para>
/// Поэтому недавние события имени хранятся <see cref="Window"/>, а переименование без нового
/// имени ждёт его столько же; не дождавшись, выдаётся без нового имени. Время — по меткам
/// событий, а не по часам. Не потокобезопасен: рассчитан на один поток обработки событий.
/// </para>
/// </remarks>
internal sealed class RenameTargets(TimeSpan window)
{
    private readonly Dictionary<ulong, (string Path, DateTime TimestampUtc)> _names = [];
    private readonly Queue<(ulong Key, DateTime TimestampUtc)> _nameOrder = new();
    private readonly Dictionary<ulong, List<PendingRename>> _waiting = [];
    private readonly Queue<(ulong Key, DateTime TimestampUtc)> _waitingOrder = new();

    public TimeSpan Window { get; } = window;

    /// <summary>Переименований, ждущих нового имени.</summary>
    public int Waiting => _waiting.Sum(w => w.Value.Count);

    /// <summary>Событие имени файла (новый объект имени для FileKey).</summary>
    public void OnName(ulong fileKey, string rawPath, DateTime timestampUtc, ICollection<ResolvedRename> output)
    {
        Expire(timestampUtc, output);
        if (fileKey == 0 || string.IsNullOrEmpty(rawPath))
        {
            return;
        }

        if (_waiting.TryGetValue(fileKey, out var renames))
        {
            var matched = renames.Where(r => timestampUtc >= r.TimestampUtc).ToList();
            foreach (var rename in matched)
            {
                renames.Remove(rename);
                output.Add(new ResolvedRename(rename, rawPath));
            }

            if (renames.Count == 0)
            {
                _waiting.Remove(fileKey);
            }

            if (matched.Count > 0)
            {
                return;
            }
        }

        _names[fileKey] = (rawPath, timestampUtc);
        _nameOrder.Enqueue((fileKey, timestampUtc));
    }

    /// <summary>Переименование завершилось успешно.</summary>
    public void OnRename(ulong fileKey, PendingRename rename, ICollection<ResolvedRename> output)
    {
        Expire(rename.TimestampUtc, output);
        if (fileKey != 0 && _names.TryGetValue(fileKey, out var name) && name.TimestampUtc >= rename.TimestampUtc)
        {
            _names.Remove(fileKey);
            output.Add(new ResolvedRename(rename, name.Path));
            return;
        }

        if (fileKey == 0)
        {
            output.Add(new ResolvedRename(rename, null));
            return;
        }

        if (!_waiting.TryGetValue(fileKey, out var list))
        {
            _waiting[fileKey] = list = [];
        }

        list.Add(rename);
        _waitingOrder.Enqueue((fileKey, rename.TimestampUtc));
    }

    /// <summary>Выдаёт переименования, не дождавшиеся имени, и забывает старые имена.</summary>
    public void Expire(DateTime nowUtc, ICollection<ResolvedRename> output)
    {
        while (_nameOrder.TryPeek(out var head) && nowUtc - head.TimestampUtc > Window)
        {
            _nameOrder.Dequeue();
            if (_names.TryGetValue(head.Key, out var name) && name.TimestampUtc == head.TimestampUtc)
            {
                _names.Remove(head.Key);
            }
        }

        while (_waitingOrder.TryPeek(out var head) && nowUtc - head.TimestampUtc > Window)
        {
            _waitingOrder.Dequeue();
            if (!_waiting.TryGetValue(head.Key, out var list))
            {
                continue;
            }

            foreach (var rename in list.Where(r => r.TimestampUtc == head.TimestampUtc).ToList())
            {
                list.Remove(rename);
                output.Add(new ResolvedRename(rename, null));
            }

            if (list.Count == 0)
            {
                _waiting.Remove(head.Key);
            }
        }
    }

    /// <summary>Выдаёт все ждущие переименования (остановка сбора).</summary>
    public void Flush(ICollection<ResolvedRename> output)
    {
        foreach (var rename in _waiting.Values.SelectMany(l => l).OrderBy(r => r.TimestampUtc))
        {
            output.Add(new ResolvedRename(rename, null));
        }

        _waiting.Clear();
        _waitingOrder.Clear();
    }
}

/// <summary>Успешное переименование: процесс, старый путь в исходном виде, время начала.</summary>
internal readonly record struct PendingRename(ProcessKey Process, string RawPath, DateTime TimestampUtc, bool IsDirectory);

/// <summary>Переименование с новым путём в исходном виде; <c>null</c> — новое имя не пришло.</summary>
internal readonly record struct ResolvedRename(PendingRename Rename, string? NewRawPath);
