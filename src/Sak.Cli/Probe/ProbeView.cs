using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>
/// Что показывает <c>sak probe</c>: дерево процессов и то, какие процессы попадают в вывод
/// и с каким отступом.
/// </summary>
/// <remarks>
/// Отступ строки — число показанных предков процесса: так запущенные за время наблюдения
/// процессы выстраиваются деревом (cmd → powershell → notepad), а события процесса
/// выводятся на уровень глубже строки его запуска.
/// </remarks>
internal sealed class ProbeView(bool showExisting)
{
    public ProcessTree Tree { get; } = new();

    /// <summary>Учитывает событие в дереве и возвращает узел его процесса.</summary>
    public ProcessTreeNode? Observe(SystemEvent systemEvent) => Tree.Apply(systemEvent);

    /// <summary>Событие попадает в вывод.</summary>
    public bool Accepts(SystemEvent systemEvent, ProcessTreeNode? node) =>
        systemEvent is not ProcessStartedEvent { AlreadyRunning: true } || showExisting;

    /// <summary>Процесс показывается узлом дерева (его запуск выведен).</summary>
    public bool IsShown(ProcessTreeNode node) => showExisting || !node.AlreadyRunning;

    /// <summary>Отступ строки события.</summary>
    public int DepthOf(SystemEvent systemEvent, ProcessTreeNode? node)
    {
        if (node is null)
        {
            return 0;
        }

        var depth = node.Ancestors.Count(IsShown);
        var isProcessLine = systemEvent is ProcessStartedEvent or ProcessStoppedEvent;
        return isProcessLine || !IsShown(node) ? depth : depth + 1;
    }

    /// <summary>Верхние узлы дерева, печатаемого в итоге: показанные процессы без показанных предков.</summary>
    public IEnumerable<ProcessTreeNode> TreeTops() =>
        Tree.Nodes
            .Where(n => !n.AlreadyRunning && (n.Parent is null || n.Parent.AlreadyRunning))
            .OrderBy(n => n.Instance.CreatedUtc);
}
