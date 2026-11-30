using Sak.Core.Events;

namespace Sak.Core.Processes;

/// <summary>
/// Дерево процессов, построенное по событиям запуска и завершения (ТЗ, PRC-05).
/// </summary>
/// <remarks>
/// <para>
/// Процесс, родитель которого неизвестен (запущен до начала наблюдения и уже завершён,
/// либо PID родителя занят другим процессом), становится корнем с пометкой
/// <see cref="ProcessTreeNode.ParentUnknown"/>.
/// </para>
/// <para>
/// При перечислении уже работающих процессов потомок может прийти раньше родителя.
/// Такой потомок ждёт процесс с PID родителя и привязывается к нему, если тот создан
/// не позже потомка; иначе PID уже выдан другому процессу и связь остаётся неизвестной.
/// </para>
/// <para>
/// Завершённые процессы остаются в дереве: их события приходят и после завершения,
/// а отчёт показывает всё дерево сессии. Не потокобезопасно.
/// </para>
/// </remarks>
public sealed class ProcessTree
{
    private readonly Dictionary<ProcessKey, ProcessTreeNode> _nodes = [];
    private readonly List<ProcessTreeNode> _roots = [];

    // PID родителя → корни, ожидающие процесс с этим PID.
    private readonly Dictionary<int, List<ProcessTreeNode>> _waiting = [];

    public int Count => _nodes.Count;

    /// <summary>Все узлы в порядке появления.</summary>
    public IEnumerable<ProcessTreeNode> Nodes => _nodes.Values;

    /// <summary>Корни в порядке появления.</summary>
    public IReadOnlyList<ProcessTreeNode> Roots => _roots;

    public bool TryGet(ProcessKey key, out ProcessTreeNode node) => _nodes.TryGetValue(key, out node!);

    /// <summary>
    /// Учитывает событие процесса. Возвращает узел процесса, к которому относится событие,
    /// или <c>null</c>, если процесс не известен дереву.
    /// </summary>
    public ProcessTreeNode? Apply(SystemEvent systemEvent) => systemEvent switch
    {
        ProcessStartedEvent started => Add(started.Instance, started.AlreadyRunning),
        ProcessStoppedEvent stopped => Update(stopped.Instance),
        _ => _nodes.GetValueOrDefault(systemEvent.Process),
    };

    /// <summary>Добавляет процесс. Повторное добавление того же экземпляра обновляет сведения о нём.</summary>
    public ProcessTreeNode Add(ProcessInstance instance, bool alreadyRunning = false)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (_nodes.TryGetValue(instance.Key, out var existing))
        {
            existing.Instance = instance;
            return existing;
        }

        var node = new ProcessTreeNode(instance, alreadyRunning);
        _nodes.Add(instance.Key, node);

        if (instance.ParentKey is { } parentKey && _nodes.TryGetValue(parentKey, out var parent))
        {
            parent.AddChild(node);
        }
        else
        {
            _roots.Add(node);
            if (instance.ParentPid is { } parentPid)
            {
                (_waiting.TryGetValue(parentPid, out var list) ? list : _waiting[parentPid] = []).Add(node);
            }
        }

        Adopt(node);
        return node;
    }

    /// <summary>Обновляет сведения о процессе (например, время и код завершения).</summary>
    public ProcessTreeNode? Update(ProcessInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (!_nodes.TryGetValue(instance.Key, out var node))
        {
            return null;
        }

        node.Instance = instance;
        return node;
    }

    /// <summary>
    /// Обход поддерева в глубину: узел, затем его потомки по времени создания.
    /// Глубина корня обхода — 0.
    /// </summary>
    public static IEnumerable<(ProcessTreeNode Node, int Depth)> Walk(ProcessTreeNode root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var stack = new Stack<(ProcessTreeNode, int)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (node, depth) = stack.Pop();
            yield return (node, depth);

            var children = node.Children.OrderByDescending(c => c.Instance.CreatedUtc);
            foreach (var child in children)
            {
                stack.Push((child, depth + 1));
            }
        }
    }

    private void Adopt(ProcessTreeNode candidate)
    {
        if (!_waiting.Remove(candidate.Instance.Pid, out var waiting))
        {
            return;
        }

        // Не подошедшие больше не ждут: процесс с этим PID создан позже них,
        // значит их настоящий родитель уже завершился и не появится.
        foreach (var child in waiting)
        {
            if (child.Parent is null && IsParentOf(candidate.Instance, child.Instance) && !candidate.IsDescendantOf(child))
            {
                _roots.Remove(child);
                candidate.AddChild(child);
            }
        }
    }

    private static bool IsParentOf(ProcessInstance parent, ProcessInstance child) =>
        child.ParentKey is { } known
            ? known == parent.Key
            : parent.CreatedUtc <= child.CreatedUtc && parent.Key != child.Key;
}
