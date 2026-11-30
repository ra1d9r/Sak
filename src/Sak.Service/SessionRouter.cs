using System.Collections.Concurrent;
using Sak.Core.Events;
using Sak.Core.Ipc;
using Sak.Core.Processes;
using Sak.Core.Sessions;
using Sak.Core.SystemState;
using Sak.Storage;

namespace Sak.Service;

/// <summary>
/// Относит события к сессиям (AGT-01): корневой процесс и все его потомки, запущенные за время
/// сессии, — сессия. Решает, какие события писать: в режиме «только сессии» — только события
/// сессий, при постоянном наблюдении — все.
/// </summary>
/// <remarks>
/// <see cref="Publish"/> вызывается из потока сборщика, <see cref="Start"/> — из канала.
/// Окончание сессии (корень и все потомки завершились) обрабатывается вне потока сборщика:
/// оно может остановить сбор, а сборщик не может ждать сам себя.
/// </remarks>
internal sealed partial class SessionRouter(
    EventWriter writer,
    SessionStore sessions,
    Func<bool> continuous,
    ILogger<SessionRouter> logger,
    Func<SystemSnapshot>? snapshot = null,
    SystemChangeStore? systemChanges = null) : IEventSink
{
    /// <summary>Пауза перед тем, как считать сессию законченной: события приходят с задержкой до ~1 с.</summary>
    internal static readonly TimeSpan FinishGrace = TimeSpan.FromSeconds(3);

    private readonly Lock _gate = new();
    private readonly Dictionary<ProcessKey, Guid> _scope = [];
    private readonly Dictionary<Guid, Tracked> _active = [];
    private readonly ConcurrentDictionary<ProcessKey, LiveProcess> _live = new();

    // Рабочие каталоги сессий — для правил шумных папок «только в проекте» (FS-04).
    private readonly ConcurrentDictionary<Guid, string> _workingDirectories = new();

    /// <summary>Число активных сессий изменилось (включить или выключить сбор).</summary>
    public event Action<int>? ActiveChanged;

    public int Active
    {
        get
        {
            lock (_gate)
            {
                return _active.Count;
            }
        }
    }

    public Session Start(SessionStartArgs args, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(args);
        var session = new Session(Guid.NewGuid(), args.Program, args.Command, args.LaunchMethod, args.WorkingDirectory, nowUtc, args.Root);
        sessions.Add(session);

        // Снимок системных мест до того, как программа начнёт работать (SYS-05): корень ещё приостановлен.
        var before = snapshot?.Invoke();
        int active;
        lock (_gate)
        {
            _scope[args.Root] = session.Id;
            _active[session.Id] = new Tracked(session) { Before = before };
            active = _active.Count;
        }

        // Запуск корня прошёл до регистрации сессии — записываем корень явно; сборщик дополнит его.
        _workingDirectories[session.Id] = session.WorkingDirectory;
        writer.Publish(new ProcessStartedEvent(nowUtc, new ProcessInstance(args.Root, null, args.RootImagePath, args.Command)), session.Id, session.WorkingDirectory);
        LogStarted(logger, session.Id, args.Program, args.Root);
        ActiveChanged?.Invoke(active);
        return session;
    }

    public void Publish(SystemEvent systemEvent)
    {
        Guid? sessionId = null;
        Tracked? finished = null;
        lock (_gate)
        {
            if (systemEvent is ProcessStartedEvent { AlreadyRunning: false, Instance.ParentKey: { } parent } started
                && _scope.TryGetValue(parent, out var parentSession)
                && _active.TryGetValue(parentSession, out var tracked))
            {
                _scope[started.Instance.Key] = parentSession;
                tracked.Live++;
            }

            if (_scope.TryGetValue(systemEvent.Process, out var id))
            {
                sessionId = id;
                if (systemEvent is ProcessStoppedEvent stopped && _active.TryGetValue(id, out var session))
                {
                    session.Live--;
                    if (stopped.Instance.Key == session.Session.RootProcess)
                    {
                        session.ExitCode = stopped.Instance.ExitCode;
                    }

                    if (session.Live <= 0)
                    {
                        _active.Remove(id);
                        session.EndedUtc = stopped.TimestampUtc;
                        finished = session;
                    }
                }
            }
        }

        switch (systemEvent)
        {
            case ProcessStartedEvent started:
                var instance = started.Instance;
                _live[instance.Key] = new LiveProcess(instance.Key, instance.ParentKey?.Pid ?? instance.ParentPid, instance.ImagePath, instance.CommandLine, sessionId);
                break;
            case ProcessStoppedEvent stopped:
                _live.TryRemove(stopped.Instance.Key, out _);
                break;
        }

        if (sessionId is not null || continuous())
        {
            writer.Publish(systemEvent, sessionId, sessionId is { } sid ? _workingDirectories.GetValueOrDefault(sid) : null);
        }

        if (finished is not null)
        {
            _ = FinishAsync(finished);
        }
    }

    /// <summary>
    /// Сессия намерения из хука (AGT-04): первый предок процесса хука, входящий в сессию.
    /// Если по предкам не найдено, а идёт ровно одна сессия с тем же рабочим каталогом — она.
    /// </summary>
    public Guid? SessionOf(IReadOnlyList<ProcessKey> ancestors, string? workingDirectory)
    {
        lock (_gate)
        {
            foreach (var key in ancestors)
            {
                if (_scope.TryGetValue(key, out var id))
                {
                    return id;
                }
            }

            if (workingDirectory is null)
            {
                return null;
            }

            var byFolder = _active.Values
                .Where(t => string.Equals(
                    t.Session.WorkingDirectory.TrimEnd('\\'),
                    workingDirectory.TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            return byFolder.Count == 1 ? byFolder[0].Session.Id : null;
        }
    }

    /// <summary>Работающие процессы по событиям сборщика (UI-03); верны, пока идёт сбор.</summary>
    public IReadOnlyList<LiveProcess> LiveProcesses() => [.. _live.Values];

    /// <summary>Сбор начат заново: прежний список устарел, перечисление при старте заполнит новый.</summary>
    public void ClearLive() => _live.Clear();

    /// <summary>Идущие сессии.</summary>
    public IReadOnlyList<Guid> ActiveIds()
    {
        lock (_gate)
        {
            return [.. _active.Keys];
        }
    }

    /// <summary>Остановка службы: идущие сессии — прерванные (п. 4.4).</summary>
    public void InterruptAll(DateTime nowUtc)
    {
        List<Tracked> active;
        lock (_gate)
        {
            active = [.. _active.Values];
            _active.Clear();
        }

        foreach (var tracked in active)
        {
            sessions.Update(tracked.Session with { EndedUtc = nowUtc, Status = SessionStatus.Interrupted });
            SaveSystemChanges(tracked, nowUtc);
        }
    }

    /// <summary>Снимок после сессии и разница со снимком до неё (SYS-02, SYS-04, SYS-05).</summary>
    private void SaveSystemChanges(Tracked tracked, DateTime nowUtc)
    {
        if (tracked.Before is not { } before || snapshot is null || systemChanges is null)
        {
            return;
        }

        try
        {
            var after = snapshot();
            systemChanges.Save(tracked.Session.Id, SystemSnapshot.Compare(before, after), before.Problems.Concat(after.Problems), nowUtc);
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException)
        {
            LogUpdateFailed(logger, tracked.Session.Id, e);
        }
    }

    private async Task FinishAsync(Tracked tracked)
    {
        await Task.Delay(FinishGrace).ConfigureAwait(false);
        try
        {
            sessions.Update(tracked.Session with { EndedUtc = tracked.EndedUtc, Status = SessionStatus.Completed, ExitCode = tracked.ExitCode });
            SaveSystemChanges(tracked, DateTime.UtcNow);
            LogFinished(logger, tracked.Session.Id, tracked.ExitCode);
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            LogUpdateFailed(logger, tracked.Session.Id, e);
        }

        ActiveChanged?.Invoke(Active);
    }

    private sealed class Tracked(Session session)
    {
        public Session Session { get; } = session;

        /// <summary>Работающих процессов сессии; корень создан до регистрации — уже 1.</summary>
        public int Live { get; set; } = 1;

        public int? ExitCode { get; set; }

        public DateTime? EndedUtc { get; set; }

        /// <summary>Снимок системных мест в начале сессии.</summary>
        public SystemSnapshot? Before { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Сессия {Id} начата: {Program}, корень {Root}")]
    private static partial void LogStarted(ILogger logger, Guid id, string program, ProcessKey root);

    [LoggerMessage(Level = LogLevel.Information, Message = "Сессия {Id} завершена, код {ExitCode}")]
    private static partial void LogFinished(ILogger logger, Guid id, int? exitCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Не удалось записать окончание сессии {Id}")]
    private static partial void LogUpdateFailed(ILogger logger, Guid id, Exception exception);
}
