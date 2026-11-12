using System.Globalization;

namespace Sak.Cli.Probe;

/// <summary>Снимок счётчиков для <c>sak probe --stats</c>.</summary>
/// <param name="Elapsed">Время с начала наблюдения.</param>
/// <param name="Counts">Счётчики по видам событий (<see cref="EventKind"/>).</param>
/// <param name="Shown">Событий в выводе (после отбора <c>--run</c>).</param>
/// <param name="Coalesced">Повторы, схлопнутые сборщиком.</param>
/// <param name="Own">События процессов Sak, отброшенные.</param>
/// <param name="Unattributed">События, не привязанные к процессу.</param>
/// <param name="Unnamed">Записи в файлы и изменения реестра без имени объекта.</param>
/// <param name="EventsLost">События, потерянные ETW.</param>
/// <param name="Cpu">Процессорное время Sak.</param>
/// <param name="WorkingSet">Рабочий набор Sak, байт.</param>
/// <param name="PrivateBytes">Частная память Sak, байт.</param>
internal sealed record StatsSample(
    TimeSpan Elapsed,
    IReadOnlyList<long> Counts,
    long Shown,
    long Coalesced,
    long Own,
    long Unattributed,
    long Unnamed,
    long EventsLost,
    TimeSpan Cpu,
    long WorkingSet,
    long PrivateBytes)
{
    public long Total => Counts.Sum();
}

/// <summary>Текст панели <c>--stats</c>: события в секунду и всего, потери, нагрузка Sak.</summary>
internal static class StatsFormatter
{
    private const int LabelWidth = 30;
    private const int NumberWidth = 10;

    private static readonly (string Group, string Label, EventKind Kind)[] Rows =
    [
        ("Процессы", "запуск", EventKind.ProcessStart),
        (string.Empty, "завершение", EventKind.ProcessStop),
        ("Файлы", "создание", EventKind.FileCreate),
        (string.Empty, "изменение", EventKind.FileWrite),
        (string.Empty, "переименование", EventKind.FileRename),
        (string.Empty, "удаление", EventKind.FileDelete),
        ("Реестр", "запись значения", EventKind.RegistrySetValue),
        (string.Empty, "удаление значения", EventKind.RegistryDeleteValue),
        (string.Empty, "создание ключа", EventKind.RegistryCreateKey),
        (string.Empty, "удаление ключа", EventKind.RegistryDeleteKey),
    ];

    /// <summary>Строки панели. Число строк постоянно: панель перерисовывается на месте.</summary>
    public static IReadOnlyList<string> Panel(StatsSample previous, StatsSample current, int processorCount)
    {
        var seconds = Math.Max((current.Elapsed - previous.Elapsed).TotalSeconds, 0.001);
        var lines = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture, $"Sak probe --stats · {current.Elapsed:hh\\:mm\\:ss} · обновление раз в секунду, Ctrl+C — остановка"),
            string.Empty,
            $"{string.Empty.PadRight(LabelWidth)}{"в секунду",NumberWidth}{"всего",NumberWidth}",
        };

        foreach (var (group, label, kind) in Rows)
        {
            lines.Add(Row(group, label, previous.Counts[(int)kind], current.Counts[(int)kind], seconds));
        }

        lines.Add(Row("Всего событий", string.Empty, previous.Total, current.Total, seconds));
        lines.Add(Row("В выводе", string.Empty, previous.Shown, current.Shown, seconds));
        lines.Add(Row("Отброшено", "повторы", previous.Coalesced, current.Coalesced, seconds));
        lines.Add(Row(string.Empty, "события Sak", previous.Own, current.Own, seconds));
        lines.Add(Row(string.Empty, "без процесса", previous.Unattributed, current.Unattributed, seconds));
        lines.Add(Row(string.Empty, "без имени объекта", previous.Unnamed, current.Unnamed, seconds));
        lines.Add(Row("Потеряно ETW", string.Empty, previous.EventsLost, current.EventsLost, seconds));
        lines.Add(string.Empty);
        lines.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Нагрузка Sak: CPU {CpuPercent(previous, current, processorCount):0.00} % всех ядер · память {Megabytes(current.WorkingSet):0} МБ (рабочий набор), {Megabytes(current.PrivateBytes):0} МБ (частная)"));
        return lines;
    }

    /// <summary>Одна строка в секунду — когда вывод перенаправлен в файл и панель не перерисовать.</summary>
    public static string Line(StatsSample previous, StatsSample current, int processorCount)
    {
        var seconds = Math.Max((current.Elapsed - previous.Elapsed).TotalSeconds, 0.001);
        long Delta(EventKind first, EventKind last)
        {
            long sum = 0;
            for (var k = (int)first; k <= (int)last; k++)
            {
                sum += current.Counts[k] - previous.Counts[k];
            }

            return sum;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{current.Elapsed:hh\\:mm\\:ss}  событий/с {(current.Total - previous.Total) / seconds:0} "
            + $"(процессы {Delta(EventKind.ProcessStart, EventKind.ProcessStop) / seconds:0}, "
            + $"файлы {Delta(EventKind.FileCreate, EventKind.FileDelete) / seconds:0}, "
            + $"реестр {Delta(EventKind.RegistrySetValue, EventKind.RegistryDeleteKey) / seconds:0})  "
            + $"потеряно {current.EventsLost}  CPU {CpuPercent(previous, current, processorCount):0.00} %  "
            + $"память {Megabytes(current.WorkingSet):0} МБ");
    }

    internal static double CpuPercent(StatsSample previous, StatsSample current, int processorCount)
    {
        var wall = (current.Elapsed - previous.Elapsed).TotalMilliseconds;
        return wall <= 0 || processorCount <= 0
            ? 0
            : (current.Cpu - previous.Cpu).TotalMilliseconds / wall / processorCount * 100;
    }

    private static string Row(string group, string label, long previous, long current, double seconds)
    {
        var title = group.Length == 0 ? $"  {string.Empty,-12} {label}" : $"  {group,-12} {label}";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{title.PadRight(LabelWidth)}{(current - previous) / seconds,NumberWidth:0}{current,NumberWidth}");
    }

    private static double Megabytes(long bytes) => bytes / 1024.0 / 1024.0;
}
