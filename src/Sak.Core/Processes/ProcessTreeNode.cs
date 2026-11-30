namespace Sak.Core.Processes;

/// <summary>Узел дерева процессов: экземпляр процесса, его родитель и потомки.</summary>
public sealed class ProcessTreeNode
{
    private readonly List<ProcessTreeNode> _children = [];

    internal ProcessTreeNode(ProcessInstance instance, bool alreadyRunning)
    {
        Instance = instance;
        AlreadyRunning = alreadyRunning;
    }

    /// <summary>Последние сведения о процессе; после завершения — с временем и кодом завершения.</summary>
    public ProcessInstance Instance { get; internal set; }

    public ProcessKey Key => Instance.Key;

    /// <summary>Процесс работал до начала наблюдения.</summary>
    public bool AlreadyRunning { get; }

    /// <summary>Родитель в дереве; <c>null</c> у корня.</summary>
    public ProcessTreeNode? Parent { get; private set; }

    /// <summary>Потомки в порядке появления в дереве.</summary>
    public IReadOnlyList<ProcessTreeNode> Children => _children;

    /// <summary>
    /// Родитель неизвестен: система не сообщила его либо его PID уже занят другим процессом.
    /// Корень, родитель которого известен, но не попал в дерево (например, процесс Sak), — не такой случай.
    /// </summary>
    public bool ParentUnknown => Parent is null && Instance.ParentKey is null;

    /// <summary>Число предков в дереве; у корня — 0.</summary>
    public int Depth
    {
        get
        {
            var depth = 0;
            for (var p = Parent; p is not null; p = p.Parent)
            {
                depth++;
            }

            return depth;
        }
    }

    /// <summary>Предки от родителя к корню.</summary>
    public IEnumerable<ProcessTreeNode> Ancestors
    {
        get
        {
            for (var p = Parent; p is not null; p = p.Parent)
            {
                yield return p;
            }
        }
    }

    /// <summary>Узел — потомок <paramref name="ancestor"/> (сам узел потомком себя не считается).</summary>
    public bool IsDescendantOf(ProcessTreeNode ancestor)
    {
        ArgumentNullException.ThrowIfNull(ancestor);
        return Ancestors.Contains(ancestor);
    }

    internal void AddChild(ProcessTreeNode child)
    {
        child.Parent = this;
        _children.Add(child);
    }
}
