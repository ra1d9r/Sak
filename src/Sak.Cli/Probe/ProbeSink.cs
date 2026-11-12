using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>Куда <c>sak probe</c> выводит события: консоль, файл.</summary>
internal interface IProbeOutput
{
    /// <param name="node">Узел процесса события; <c>null</c>, если процесс не известен дереву.</param>
    /// <param name="depth">Отступ строки (уровень в дереве).</param>
    void Write(SystemEvent systemEvent, ProcessTreeNode? node, int depth);
}

/// <summary>
/// Приёмник событий сборщика: обновляет дерево процессов и передаёт отобранные события в выводы.
/// Вызывается из потока сборщика.
/// </summary>
/// <param name="counters">Счётчики для <c>--stats</c>: учитываются все события сборщика, до отбора.</param>
internal sealed class ProbeSink(ProbeView view, IReadOnlyList<IProbeOutput> outputs, EventCounters? counters = null) : IEventSink
{
    public void Publish(SystemEvent systemEvent)
    {
        counters?.Count(systemEvent);
        var node = view.Observe(systemEvent);
        if (!view.Accepts(systemEvent, node))
        {
            return;
        }

        counters?.Shown();

        var depth = view.DepthOf(systemEvent, node);
        foreach (var output in outputs)
        {
            output.Write(systemEvent, node, depth);
        }
    }
}
