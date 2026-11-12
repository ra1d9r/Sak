using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>
/// Что показывает <c>sak probe</c>: дерево процессов и то, какие процессы попадают в вывод
/// и с каким отступом.
/// </summary>
/// <remarks>
/// <para>
/// Отступ строки — число показанных предков процесса: так запущенные за время наблюдения
/// процессы выстраиваются деревом (cmd → powershell → notepad), а события процесса
/// выводятся на уровень глубже строки его запуска.
/// </para>
/// <para>
/// В режиме <c>--run</c> показывается только дерево программы, запущенной Sak: процессы,
/// родитель которых — Sak, и все их потомки. Счётчики режима читаются из любого потока,
/// остальное — только из потока сборщика.
/// </para>
/// </remarks>
internal sealed class ProbeView
{
    private readonly bool _showExisting;
    private readonly int? _launcherPid;
    private readonly int? _attachPid;
    private readonly HashSet<ProcessKey> _scope = [];
    private readonly List<ProcessTreeNode> _targets = [];
    private int _liveInScope;
    private int _targetsStarted;

    /// <param name="showExisting">Показывать процессы, работавшие до начала наблюдения.</param>
    /// <param name="launcherPid">PID процесса Sak, запускающего программу (<c>--run</c>); <c>null</c> — показывать всё.</param>
    /// <param name="attachPid">
    /// PID уже работающего процесса (<c>--attach</c>): показываются он и его потомки,
    /// запущенные за время наблюдения.
    /// </param>
    public ProbeView(bool showExisting, int? launcherPid = null, int? attachPid = null)
    {
        _showExisting = showExisting;
        _launcherPid = launcherPid;
        _attachPid = attachPid;
    }

    public ProcessTree Tree { get; } = new();

    public bool IsRunMode => _launcherPid is not null || _attachPid is not null;

    /// <summary>Режим <c>--run</c>: сколько процессов дерева программы ещё работает.</summary>
    public int LiveInScope => Volatile.Read(ref _liveInScope);

    /// <summary>Режим <c>--run</c>: запуск программы замечен сборщиком.</summary>
    public bool TargetStarted => Volatile.Read(ref _targetsStarted) > 0;

    /// <summary>Учитывает событие в дереве и возвращает узел его процесса.</summary>
    public ProcessTreeNode? Observe(SystemEvent systemEvent)
    {
        var node = Tree.Apply(systemEvent);
        if (IsRunMode && node is not null)
        {
            TrackScope(systemEvent, node);
        }

        return node;
    }

    /// <summary>Событие попадает в вывод.</summary>
    public bool Accepts(SystemEvent systemEvent, ProcessTreeNode? node) => IsRunMode
        ? node is not null && _scope.Contains(node.Key)
        : systemEvent is not ProcessStartedEvent { AlreadyRunning: true } || _showExisting;

    /// <summary>Процесс показывается узлом дерева (его запуск выведен).</summary>
    public bool IsShown(ProcessTreeNode node) => IsRunMode
        ? _scope.Contains(node.Key)
        : _showExisting || !node.AlreadyRunning;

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

    /// <summary>
    /// Верхние узлы дерева, печатаемого в итоге: программы, запущенные Sak (<c>--run</c>),
    /// или процессы, запущенные за время наблюдения, без таких же предков.
    /// </summary>
    public IEnumerable<ProcessTreeNode> TreeTops() => IsRunMode
        ? _targets
        : Tree.Nodes
            .Where(n => !n.AlreadyRunning && (n.Parent is null || n.Parent.AlreadyRunning))
            .OrderBy(n => n.Instance.CreatedUtc);

    private void TrackScope(SystemEvent systemEvent, ProcessTreeNode node)
    {
        switch (systemEvent)
        {
            case ProcessStartedEvent { AlreadyRunning: true } existing when existing.Instance.Pid == _attachPid:
                if (_scope.Add(node.Key))
                {
                    Interlocked.Increment(ref _liveInScope);
                    _targets.Add(node);
                    Interlocked.Increment(ref _targetsStarted);
                }

                break;

            case ProcessStartedEvent { AlreadyRunning: false } started:
                var isTarget = started.Instance.ParentPid == _launcherPid;
                if ((isTarget || (node.Parent is { } parent && _scope.Contains(parent.Key))) && _scope.Add(node.Key))
                {
                    Interlocked.Increment(ref _liveInScope);
                    if (isTarget)
                    {
                        _targets.Add(node);
                        Interlocked.Increment(ref _targetsStarted);
                    }
                }

                break;

            case ProcessStoppedEvent when _scope.Contains(node.Key):
                Interlocked.Decrement(ref _liveInScope);
                break;
        }
    }
}
