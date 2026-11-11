using Sak.Core.Processes;

namespace Sak.Collectors.Etw;

/// <summary>
/// Схлопывает повторы: одна и та же операция одного процесса над одним объектом
/// передаётся не чаще раза в <see cref="Window"/>.
/// </summary>
/// <remarks>
/// Запись в файл журнала или установка значения реестра в цикле порождает сотни
/// одинаковых событий, ценность из них несёт только первое. Сравнение путей — без учёта регистра.
/// Не потокобезопасен: рассчитан на один поток обработки событий.
/// </remarks>
internal sealed class EventCoalescer(TimeSpan window, int purgeThreshold = 50_000)
{
    private readonly Dictionary<Entry, DateTime> _lastEmitted = new(EntryComparer.Instance);

    public TimeSpan Window { get; } = window;

    public int Count => _lastEmitted.Count;

    public bool ShouldEmit(ProcessKey process, int kind, string target, DateTime timestampUtc)
    {
        var entry = new Entry(process, kind, target);
        if (_lastEmitted.TryGetValue(entry, out var last) && timestampUtc - last < Window)
        {
            return false;
        }

        if (_lastEmitted.Count >= purgeThreshold)
        {
            Purge(timestampUtc);
        }

        _lastEmitted[entry] = timestampUtc;
        return true;
    }

    private void Purge(DateTime nowUtc)
    {
        foreach (var stale in _lastEmitted.Where(e => nowUtc - e.Value >= Window).Select(e => e.Key).ToList())
        {
            _lastEmitted.Remove(stale);
        }
    }

    private readonly record struct Entry(ProcessKey Process, int Kind, string Target);

    private sealed class EntryComparer : IEqualityComparer<Entry>
    {
        public static readonly EntryComparer Instance = new();

        public bool Equals(Entry x, Entry y) =>
            x.Process == y.Process && x.Kind == y.Kind && string.Equals(x.Target, y.Target, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(Entry obj) =>
            HashCode.Combine(obj.Process, obj.Kind, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Target));
    }
}
