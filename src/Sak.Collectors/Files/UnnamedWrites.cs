using Sak.Core.Processes;

namespace Sak.Collectors.Files;

/// <summary>
/// Записи в файл, имя которого в момент записи неизвестно.
/// </summary>
/// <remarks>
/// <para>
/// У части записей событие несёт только FileKey, а имя для этого FileKey приходит позже
/// отдельным событием имени (замер D-011: у <c>npm install</c> так 7 784 записи из 27 560,
/// и для всех имя пришло после записи). Такая запись ждёт имени <see cref="Window"/>;
/// не дождавшись, считается записью без имени (D-007).
/// </para>
/// <para>
/// Повторные записи одного процесса в один FileKey, пока ждут имени, хранятся один раз.
/// Время — по меткам событий. Не потокобезопасен: рассчитан на один поток обработки событий.
/// </para>
/// </remarks>
internal sealed class UnnamedWrites(TimeSpan window, int capacity = 100_000)
{
    private readonly Dictionary<ulong, List<PendingWrite>> _waiting = [];
    private readonly Queue<(ulong Key, DateTime TimestampUtc)> _order = new();
    private int _count;

    public TimeSpan Window { get; } = window;

    /// <summary>Записей, ждущих имени.</summary>
    public int Waiting => _count;

    /// <summary>
    /// Ставит запись в ожидание. <c>false</c> — места нет или FileKey неизвестен: запись
    /// сразу считается записью без имени.
    /// </summary>
    public bool Add(ulong fileKey, PendingWrite write, ICollection<PendingWrite> expired)
    {
        Expire(write.TimestampUtc, expired);
        if (fileKey == 0 || _count >= capacity)
        {
            return false;
        }

        if (!_waiting.TryGetValue(fileKey, out var list))
        {
            _waiting[fileKey] = list = [];
        }

        if (list.Exists(w => w.Process == write.Process))
        {
            return true;
        }

        list.Add(write);
        _count++;
        _order.Enqueue((fileKey, write.TimestampUtc));
        return true;
    }

    /// <summary>Событие имени для FileKey: ждущие записи получают имя.</summary>
    public void OnName(ulong fileKey, string rawPath, DateTime timestampUtc, ICollection<(PendingWrite Write, string RawPath)> resolved, ICollection<PendingWrite> expired)
    {
        Expire(timestampUtc, expired);
        if (fileKey == 0 || string.IsNullOrEmpty(rawPath) || !_waiting.Remove(fileKey, out var list))
        {
            return;
        }

        _count -= list.Count;
        foreach (var write in list)
        {
            resolved.Add((write, rawPath));
        }
    }

    /// <summary>Записи, ждущие дольше <see cref="Window"/>, уходят в <paramref name="expired"/>.</summary>
    public void Expire(DateTime nowUtc, ICollection<PendingWrite> expired)
    {
        while (_order.TryPeek(out var head) && nowUtc - head.TimestampUtc > Window)
        {
            _order.Dequeue();
            if (!_waiting.TryGetValue(head.Key, out var list))
            {
                continue;
            }

            var removed = list.RemoveAll(w =>
            {
                if (w.TimestampUtc != head.TimestampUtc)
                {
                    return false;
                }

                expired.Add(w);
                return true;
            });
            _count -= removed;
            if (list.Count == 0)
            {
                _waiting.Remove(head.Key);
            }
        }
    }

    /// <summary>Все ждущие записи — без имени (остановка сбора).</summary>
    public void Flush(ICollection<PendingWrite> expired)
    {
        foreach (var write in _waiting.Values.SelectMany(l => l))
        {
            expired.Add(write);
        }

        _waiting.Clear();
        _order.Clear();
        _count = 0;
    }
}

/// <summary>Запись в файл без имени: процесс, PID для статистики, время.</summary>
internal readonly record struct PendingWrite(ProcessKey Process, int Pid, DateTime TimestampUtc);
