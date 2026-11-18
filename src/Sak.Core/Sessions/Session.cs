using Sak.Core.Processes;

namespace Sak.Core.Sessions;

/// <summary>
/// Сессия наблюдения: программа и все её потомки за время работы (ТЗ, AGT-01, AGT-02).
/// </summary>
/// <param name="Id">Идентификатор сессии.</param>
/// <param name="Program">Агент или программа: имя исполняемого файла (<c>claude</c>, <c>npm</c>).</param>
/// <param name="Command">Команда запуска, как её ввёл пользователь.</param>
/// <param name="LaunchMethod">Способ запуска.</param>
/// <param name="WorkingDirectory">Рабочий каталог: всё внутри него считается «в проекте».</param>
/// <param name="RootProcess">Корневой экземпляр процесса; <c>null</c>, пока процесс не запущен.</param>
/// <param name="ExitCode">Код завершения корневого процесса, если известен.</param>
public sealed record Session(
    Guid Id,
    string Program,
    string Command,
    LaunchMethod LaunchMethod,
    string WorkingDirectory,
    DateTime StartedUtc,
    ProcessKey? RootProcess = null,
    DateTime? EndedUtc = null,
    SessionStatus Status = SessionStatus.Running,
    int? ExitCode = null);

public enum SessionStatus
{
    Running,
    Completed,

    /// <summary>Сессия прервана: служба или Sak завершились до окончания программы.</summary>
    Interrupted,
}

/// <summary>Как запущена сессия (AGT-02).</summary>
public enum LaunchMethod
{
    /// <summary><c>sak run -- &lt;команда&gt;</c>.</summary>
    Cli,

    /// <summary>Кнопка «Новая сессия» в окне.</summary>
    Window,

    /// <summary>Подключение к уже работающему процессу (AGT-03).</summary>
    Attach,
}
