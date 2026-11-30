using Sak.Core.Processes;
using Sak.Core.Sessions;

namespace Sak.Core.Correlation;

/// <summary>
/// Разбор сессии (AGT-07, UI-03): процессы с привязкой к приложениям, изменения файлов и реестра
/// по зонам с классами достоверности, сводки шумных папок.
/// </summary>
/// <param name="Files">Изменения файлов, кроме временных и шумных папок.</param>
/// <param name="TemporaryFiles">Файлы, созданные и удалённые (или переименованные) в сессии.</param>
/// <param name="Noisy">Сводки шумных папок (FS-04).</param>
/// <param name="Intents">Намерения агента (AGT-04); пусто, если хуков не было.</param>
public sealed record SessionReport(
    Session Session,
    IReadOnlyList<ReportProcess> Processes,
    IReadOnlyList<FileChange> Files,
    IReadOnlyList<FileChange> TemporaryFiles,
    IReadOnlyList<RegistryChange> Registry,
    IReadOnlyList<NoisyFolderSummary> Noisy,
    IReadOnlyList<AgentIntent> Intents,
    long EventsLost)
{
    /// <summary>Системные изменения: автозапуск, службы, задачи, переменные окружения, пакеты (SYS-02, SYS-04).</summary>
    public IReadOnlyList<ReportSystemChange> SystemChanges { get; init; } = [];

    /// <summary>Что не удалось прочитать при снимках системы: отчёт в этой части может быть неполным (UI-06).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>«Заявлено ↔ сделано» (AGT-05); пусто, если команд агента нет.</summary>
    public DeclaredReport Declared { get; init; } = DeclaredReport.Empty;

    /// <summary>Срабатывания правил чувствительных зон (AGT-06).</summary>
    public IReadOnlyList<SensitiveAlert> Alerts { get; init; } = [];
}

/// <summary>Процесс сессии.</summary>
/// <param name="App">Привязка к приложению каталога (PRC-06); <c>null</c>, если не найдена.</param>
public sealed record ReportProcess(
    ProcessKey Key,
    ProcessKey? Parent,
    string? ImagePath,
    string? CommandLine,
    DateTime? ExitedUtc,
    int? ExitCode,
    AppLink? App)
{
    public string Name => System.IO.Path.GetFileName(ImagePath) is { Length: > 0 } name ? name : $"PID {Key.Pid}";
}

/// <summary>Сводка шумной папки (FS-04): сколько файлов и операций, без перечня файлов.</summary>
public sealed record NoisyFolderSummary(
    string Folder,
    ChangeZone Zone,
    long Files,
    long Creates,
    long Writes,
    long Renames,
    long Deletes,
    IReadOnlyList<string> Processes,
    DateTime FirstUtc,
    DateTime LastUtc);

/// <summary>Намерение агента (AGT-04): инструмент или команда с параметрами.</summary>
/// <param name="Tool">Инструмент агента: Bash, Edit, Write, …</param>
/// <param name="Summary">Главный параметр: команда, путь файла.</param>
/// <param name="Phase">pre — до выполнения, post — после.</param>
/// <param name="Decision">Решение Sak по действию: <c>null</c> — разрешено, иначе «blocked: правило: причина» (AGT-13).</param>
public sealed record AgentIntent(DateTime TimeUtc, string Agent, string Tool, string Summary, string Phase, string? Details, string? Decision = null)
{
    public bool Blocked => Decision?.StartsWith("blocked", StringComparison.Ordinal) == true;
}
