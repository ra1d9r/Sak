using Sak.Core.Processes;

namespace Sak.Core.Sessions;

/// <summary>
/// Сессия наблюдения: программа и все её потомки за время работы (ТЗ, AGT-01, AGT-02).
/// </summary>
/// <param name="Id">Идентификатор сессии.</param>
/// <param name="Command">Команда запуска, как её ввёл пользователь.</param>
/// <param name="WorkingDirectory">Рабочий каталог: всё внутри него считается «в проекте».</param>
/// <param name="RootProcess">Корневой экземпляр процесса; <c>null</c>, пока процесс не запущен.</param>
public sealed record Session(
    Guid Id,
    string Command,
    string WorkingDirectory,
    DateTime StartedUtc,
    ProcessKey? RootProcess = null,
    DateTime? EndedUtc = null,
    SessionStatus Status = SessionStatus.Running);

public enum SessionStatus
{
    Running,
    Completed,

    /// <summary>Сессия прервана: служба или Sak завершились до окончания программы.</summary>
    Interrupted,
}
