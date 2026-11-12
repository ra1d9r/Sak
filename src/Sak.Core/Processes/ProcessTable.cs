namespace Sak.Core.Processes;

/// <summary>
/// Таблица живых процессов: сопоставляет PID с текущим экземпляром процесса и
/// определяет родителя с учётом повторного использования PID (ТЗ, PRC-03, PRC-05).
/// </summary>
/// <remarks>
/// Не потокобезопасна: рассчитана на один поток обработки событий сборщика.
/// </remarks>
public sealed class ProcessTable
{
    /// <summary>
    /// Сколько после завершения процесса его события ещё привязываются к нему.
    /// События с разных ядер приходят не строго по порядку: запись процесса может
    /// прийти уже после события о его завершении.
    /// </summary>
    public static readonly TimeSpan StoppedGracePeriod = TimeSpan.FromSeconds(5);

    private const int RecentlyStoppedPurgeThreshold = 1_000;

    private readonly Dictionary<int, ProcessInstance> _live = [];

    // Последний завершившийся экземпляр по PID — для запоздавших событий.
    private readonly Dictionary<int, ProcessInstance> _recentlyStopped = [];

    // PID потомка → PID родителя, который ещё не встречался. При перечислении уже
    // работающих процессов (rundown) потомок может прийти раньше родителя.
    private readonly Dictionary<int, int> _orphans = [];

    public int Count => _live.Count;

    public IReadOnlyCollection<ProcessInstance> Live => _live.Values;

    /// <summary>
    /// Регистрирует запуск процесса и возвращает его экземпляр с определённым родителем.
    /// </summary>
    /// <remarks>
    /// Родитель считается известным, только если по его PID живёт процесс, созданный
    /// не позже потомка. Иначе PID родителя уже принадлежит другому процессу (родитель
    /// завершился и PID выдан заново), и связь помечается как неизвестная.
    /// Если PID уже занят в таблице, значит событие завершения прежнего процесса потеряно —
    /// прежняя запись заменяется.
    /// </remarks>
    public ProcessInstance OnStarted(int pid, int parentPid, DateTime createdUtc, string? imagePath, string? commandLine)
    {
        var key = new ProcessKey(pid, createdUtc);
        var parent = ResolveParent(pid, parentPid, createdUtc);
        var instance = new ProcessInstance(key, parent, imagePath, commandLine)
        {
            ParentPid = parentPid > 0 && parentPid != pid ? parentPid : null,
        };

        _live[pid] = instance;
        _orphans.Remove(pid);
        if (parent is null && parentPid != pid && parentPid > 0)
        {
            _orphans[pid] = parentPid;
        }

        AdoptOrphans(instance);
        return _live[pid];
    }

    /// <summary>
    /// Регистрирует завершение процесса. Возвращает завершённый экземпляр
    /// или <c>null</c>, если процесс не был известен (запущен и завершён вне наблюдения).
    /// </summary>
    public ProcessInstance? OnStopped(int pid, DateTime exitedUtc, int? exitCode)
    {
        _orphans.Remove(pid);
        if (!_live.Remove(pid, out var instance))
        {
            return null;
        }

        var stopped = instance with { ExitedUtc = exitedUtc, ExitCode = exitCode };
        if (_recentlyStopped.Count >= RecentlyStoppedPurgeThreshold)
        {
            PurgeRecentlyStopped(exitedUtc);
        }

        _recentlyStopped[pid] = stopped;
        return stopped;
    }

    public bool TryGetLive(int pid, out ProcessInstance instance) =>
        _live.TryGetValue(pid, out instance!);

    /// <summary>
    /// Находит экземпляр процесса, которому принадлежит событие с данным PID и временем.
    /// </summary>
    /// <remarks>
    /// Живой процесс подходит, если создан не позже события. Иначе событие может
    /// принадлежать недавно завершившемуся процессу с тем же PID — если оно пришло
    /// не позже <see cref="StoppedGracePeriod"/> после его завершения.
    /// </remarks>
    public bool TryGetForEvent(int pid, DateTime eventUtc, out ProcessInstance instance)
    {
        var hasLive = _live.TryGetValue(pid, out var live);
        if (hasLive && live!.CreatedUtc <= eventUtc)
        {
            instance = live;
            return true;
        }

        if (_recentlyStopped.TryGetValue(pid, out var stopped)
            && stopped.CreatedUtc <= eventUtc
            && eventUtc <= stopped.ExitedUtc + StoppedGracePeriod)
        {
            instance = stopped;
            return true;
        }

        instance = live!;
        return hasLive;
    }

    public bool TryGet(ProcessKey key, out ProcessInstance instance) =>
        _live.TryGetValue(key.Pid, out instance!) && instance.Key == key;

    private void PurgeRecentlyStopped(DateTime nowUtc)
    {
        foreach (var (pid, stopped) in _recentlyStopped.ToArray())
        {
            if (stopped.ExitedUtc + StoppedGracePeriod < nowUtc)
            {
                _recentlyStopped.Remove(pid);
            }
        }
    }

    private ProcessKey? ResolveParent(int pid, int parentPid, DateTime childCreatedUtc)
    {
        if (parentPid == pid || !_live.TryGetValue(parentPid, out var parent))
        {
            return null;
        }

        return parent.CreatedUtc <= childCreatedUtc ? parent.Key : null;
    }

    /// <summary>
    /// Привязывает к появившемуся процессу потомков, ожидавших родителя с его PID.
    /// Если новый процесс создан позже потомка, это уже другой процесс с тем же PID:
    /// настоящий родитель потомка завершился, и связь остаётся неизвестной навсегда.
    /// </summary>
    private void AdoptOrphans(ProcessInstance candidate)
    {
        if (!_orphans.ContainsValue(candidate.Pid))
        {
            return;
        }

        foreach (var (childPid, parentPid) in _orphans.ToArray())
        {
            if (parentPid != candidate.Pid)
            {
                continue;
            }

            _orphans.Remove(childPid);
            if (_live.TryGetValue(childPid, out var child) && candidate.CreatedUtc <= child.CreatedUtc)
            {
                _live[childPid] = child with { ParentKey = candidate.Key };
            }
        }
    }
}
