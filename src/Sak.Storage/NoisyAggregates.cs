using Sak.Core.Events;

namespace Sak.Storage;

/// <summary>
/// Накопление сводок шумных папок (FS-04) в памяти писателя: число разных файлов и операций по
/// ключу «папка + процесс + сессия». В базу уходят приращения операций за пакет и текущее число
/// разных файлов. Только поток записи.
/// </summary>
internal sealed class NoisyAggregates
{
    /// <summary>Сверх этого разных файлов на сводку не запоминается — число файлов дальше растёт по созданиям.</summary>
    private const int MaxDistinct = 200_000;

    private readonly Dictionary<Key, Entry> _entries = [];

    public void Add(Key key, FileEvent file)
    {
        if (!_entries.TryGetValue(key, out var entry))
        {
            _entries[key] = entry = new Entry(file.TimestampUtc);
        }

        if (entry.Paths.Count < MaxDistinct)
        {
            if (entry.Paths.Add(file.Path))
            {
                entry.Files++;
            }
        }
        else if (file.Operation == FileOperation.Create)
        {
            entry.Files++;
        }

        switch (file.Operation)
        {
            case FileOperation.Create:
                entry.Creates++;
                break;
            case FileOperation.Write:
                entry.Writes++;
                break;
            case FileOperation.Rename:
                entry.Renames++;
                break;
            case FileOperation.Delete:
                entry.Deletes++;
                break;
        }

        entry.First = file.TimestampUtc < entry.First ? file.TimestampUtc : entry.First;
        entry.Last = file.TimestampUtc > entry.Last ? file.TimestampUtc : entry.Last;
    }

    /// <summary>Приращения операций с прошлого вызова и текущее число разных файлов.</summary>
    public Delta TakeDelta(Key key)
    {
        var e = _entries[key];
        var delta = new Delta(e.Files, e.Creates, e.Writes, e.Renames, e.Deletes, e.First, e.Last);
        e.Creates = e.Writes = e.Renames = e.Deletes = 0;
        return delta;
    }

    public readonly record struct Key(string Folder, long ProcessId, Guid? SessionId);

    public readonly record struct Delta(long Files, long Creates, long Writes, long Renames, long Deletes, DateTime First, DateTime Last);

    private sealed class Entry(DateTime first)
    {
        public HashSet<string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public long Files { get; set; }

        public long Creates { get; set; }

        public long Writes { get; set; }

        public long Renames { get; set; }

        public long Deletes { get; set; }

        public DateTime First { get; set; } = first;

        public DateTime Last { get; set; } = first;
    }
}
