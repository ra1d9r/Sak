using System.Globalization;
using Sak.Core.Correlation;
using Sak.Core.Processes;

namespace Sak.UI.ViewModels;

/// <summary>Экран сессии (UI-03, AGT-07): сводка, изменения по зонам, команды агента, дерево процессов.</summary>
public sealed class SessionReportViewModel
{
    public SessionReportViewModel(SessionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        Report = report;
        var s = report.Session;
        var names = report.Processes.ToDictionary(p => p.Key, p => p.Name);
        string Show(string path) => DisplayPath(path, s.WorkingDirectory);
        string Who(IEnumerable<ProcessKey> keys) => string.Join(", ", keys.Select(k => names.TryGetValue(k, out var n) ? n : $"PID {k.Pid}").Distinct());

        Title = s.Command;
        Subtitle = $"{s.Program} · {s.WorkingDirectory}";
        Started = s.StartedUtc.ToLocalTime().ToString("G", CultureInfo.CurrentCulture);
        Duration = ((s.EndedUtc ?? DateTime.UtcNow) - s.StartedUtc).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
        Status = SessionMarkdown.Status(s);

        var warnings = new List<string>();
        if (report.EventsLost > 0)
        {
            warnings.Add($"За время сессии ETW потерял {report.EventsLost} событий: отчёт может быть неполным.");
        }

        if (s.Status == Core.Sessions.SessionStatus.Interrupted)
        {
            warnings.Add("Сессия прервана: служба остановилась раньше программы, события после этого не записаны.");
        }

        warnings.AddRange(report.Notes.Select(n => $"Снимок системы неполный: {n}."));
        Warning = warnings.Count == 0 ? null : string.Join(" ", warnings);

        SystemChanges =
        [
            .. report.SystemChanges.Select(c => new ChangeRow(
                SessionMarkdown.SystemKind(c.Kind),
                c.Name,
                SessionMarkdown.Change(c.Change),
                c.Confidence,
                $"{c.Basis}. Было: {c.Before ?? "—"}. Стало: {c.After ?? "—"}",
                Who(c.Processes),
                string.Empty)),
        ];

        Changes =
        [
            .. report.Files.Select(f => new ChangeRow(
                Zone(f.Zone),
                f.Kind == FileChangeKind.Renamed && f.Counterpart is { } other ? $"{Show(f.Path)} ↔ {Show(other)}" : Show(f.Path),
                SessionMarkdown.Kind(f.Kind),
                f.Confidence,
                f.Basis,
                Who(f.Processes),
                f.LastUtc.ToLocalTime().ToString("T", CultureInfo.CurrentCulture))),
            .. report.Noisy.Select(n => new ChangeRow(
                Zone(n.Zone),
                Show(n.Folder),
                $"сводка: {n.Files} файлов",
                Confidence.Confirmed,
                $"шумная папка, события хранятся сводкой (FS-04): создано {n.Creates}, изменено {n.Writes}, переименовано {n.Renames}, удалено {n.Deletes}",
                string.Join(", ", n.Processes),
                n.LastUtc.ToLocalTime().ToString("T", CultureInfo.CurrentCulture))),
        ];
        Changes = [.. Changes.OrderBy(c => c.Zone switch { "В рабочем каталоге" => 0, "Вне рабочего каталога" => 1, _ => 2 }).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)];

        Registry =
        [
            .. report.Registry.Select(r => new ChangeRow(
                Zone(r.Zone),
                r.ValueName is { Length: > 0 } value ? $"{r.KeyPath}  [{value}]" : r.KeyPath,
                SessionMarkdown.Kind(r.Kind),
                r.Confidence,
                r.Basis,
                Who(r.Processes),
                r.LastUtc.ToLocalTime().ToString("T", CultureInfo.CurrentCulture))),
        ];

        var commands = report.Declared.Commands.GroupBy(c => c.Intent).ToDictionary(g => g.Key, g => g.First());
        Intents =
        [
            .. report.Intents.Where(i => i.Phase is "pre" or "prompt").Select(i => new IntentRow(
                i.TimeUtc.ToLocalTime().ToString("T", CultureInfo.CurrentCulture),
                i.Phase == "prompt" ? "запрос" : i.Blocked ? $"⛔ {i.Tool}" : i.Tool,
                i.Summary,
                commands.TryGetValue(i, out var c) ? c.Effects.Count : 0,
                commands.TryGetValue(i, out var u) ? u.Undeclared : 0)),
        ];

        Alerts =
        [
            .. report.Alerts.Select(a => new AlertRow(
                a.Severity == AlertSeverity.Critical ? "критично" : "внимание",
                a.Severity == AlertSeverity.Critical,
                a.Title,
                Show(a.Target),
                a.What,
                a.Process,
                a.TimeUtc?.ToLocalTime().ToString("T", CultureInfo.CurrentCulture) ?? "—",
                a.Command ?? string.Empty)),
        ];

        Undeclared =
        [
            .. report.Declared.Undeclared.Select(e => new UndeclaredRow(
                e.Intent is { } index ? $"{report.Declared.Commands[index].Intent.Tool}: {report.Declared.Commands[index].Intent.Summary}" : string.Empty,
                Show(e.Name),
                e.What,
                e.Reason)),
        ];

        var keys = report.Processes.Select(p => p.Key).ToHashSet();
        var children = report.Processes.Where(p => p.Parent is { } parent && keys.Contains(parent)).ToLookup(p => p.Parent!.Value);
        ProcessNode Node(ReportProcess p) => new(p, [.. children[p.Key].OrderBy(c => c.Key.CreatedUtc).Select(Node)]);
        Processes = [.. report.Processes.Where(p => p.Parent is not { } parent || !keys.Contains(parent)).OrderBy(p => p.Key.CreatedUtc).Select(Node)];

        var files = report.Files;
        Summary =
        [
            new SummaryItem("В рабочем каталоге", files.Count(f => f.Zone == ChangeZone.Project) + report.Noisy.Count(n => n.Zone == ChangeZone.Project)),
            new SummaryItem("Вне рабочего каталога", files.Count(f => f.Zone == ChangeZone.Outside) + report.Registry.Count(r => r.Zone == ChangeZone.Outside) + report.Noisy.Count(n => n.Zone == ChangeZone.Outside)),
            new SummaryItem("Система", files.Count(f => f.Zone == ChangeZone.System) + report.Registry.Count(r => r.Zone == ChangeZone.System) + report.Noisy.Count(n => n.Zone == ChangeZone.System)),
            new SummaryItem("Системных изменений", report.SystemChanges.Count),
            new SummaryItem("Процессов", report.Processes.Count),
            new SummaryItem("Команд агента", Intents.Count),
            new SummaryItem("Незаявленных эффектов", report.Declared.Undeclared.Count()),
            new SummaryItem("Чувствительные зоны", report.Alerts.Count),
        ];
        TemporaryNote = report.TemporaryFiles.Count == 0
            ? null
            : $"Ещё {report.TemporaryFiles.Count} временных файлов (созданы и удалены в сессии) — в отчёте Markdown.";
    }

    public SessionReport Report { get; }

    public string Title { get; }

    public string Subtitle { get; }

    public string Started { get; }

    public string Duration { get; }

    public string Status { get; }

    public string? Warning { get; }

    public bool HasWarning => Warning is not null;

    public string? TemporaryNote { get; }

    public IReadOnlyList<SummaryItem> Summary { get; }

    public IReadOnlyList<ChangeRow> Changes { get; }

    public IReadOnlyList<ChangeRow> Registry { get; }

    /// <summary>Автозапуск, службы, задачи, переменные окружения, пакеты (SYS-02, SYS-04).</summary>
    public IReadOnlyList<ChangeRow> SystemChanges { get; }

    public bool NoSystemChanges => SystemChanges.Count == 0;

    public IReadOnlyList<IntentRow> Intents { get; }

    public bool HasIntents => Intents.Count > 0;

    /// <summary>Срабатывания правил чувствительных зон (AGT-06).</summary>
    public IReadOnlyList<AlertRow> Alerts { get; }

    public bool NoAlerts => Alerts.Count == 0;

    /// <summary>Незаявленные эффекты (AGT-05).</summary>
    public IReadOnlyList<UndeclaredRow> Undeclared { get; }

    public bool NoUndeclared => Undeclared.Count == 0;

    public bool NoIntents => Intents.Count == 0;

    public IReadOnlyList<ProcessNode> Processes { get; }

    public string Markdown() => SessionMarkdown.Render(Report);

    public string SuggestedFileName() =>
        $"sak-{Report.Session.Program}-{Report.Session.StartedUtc.ToLocalTime():yyyyMMdd-HHmm}.md";

    /// <summary>Путь в проекте — относительно рабочего каталога, в профиле — через «~».</summary>
    internal static string DisplayPath(string path, string workingDirectory)
    {
        var project = ChangeZones.WithSeparator(workingDirectory);
        if (path.StartsWith(project, StringComparison.OrdinalIgnoreCase))
        {
            return "." + path[(project.Length - 1)..];
        }

        var profile = ChangeZones.WithSeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        return path.StartsWith(profile, StringComparison.OrdinalIgnoreCase) ? "~" + path[(profile.Length - 1)..] : path;
    }

    private static string Zone(ChangeZone zone) => zone switch
    {
        ChangeZone.Project => "В рабочем каталоге",
        ChangeZone.Outside => "Вне рабочего каталога",
        _ => "Система",
    };
}

/// <summary>Строка изменения: файл, папка-сводка или реестр.</summary>
public sealed record ChangeRow(string Zone, string Path, string What, Confidence Confidence, string Basis, string Processes, string Time)
{
    public string ConfidenceText => SessionMarkdown.Class(Confidence);

    public bool IsConfirmed => Confidence == Confidence.Confirmed;

    public bool IsObserved => Confidence == Confidence.Observed;

    public bool IsAssumed => Confidence == Confidence.Assumed;
}

public sealed record IntentRow(string Time, string Tool, string Summary, int Effects = 0, int Undeclared = 0)
{
    public string UndeclaredText => Undeclared > 0 ? $"⚠ {Undeclared}" : string.Empty;
}

/// <summary>Срабатывание правила чувствительной зоны.</summary>
public sealed record AlertRow(string Level, bool IsCritical, string Rule, string Target, string What, string Process, string Time, string Command);

/// <summary>Незаявленный эффект: команда, объект, что произошло, почему не следует из команды.</summary>
public sealed record UndeclaredRow(string Command, string Effect, string What, string Reason);

public sealed record SummaryItem(string Label, int Count);

/// <summary>Процесс в дереве сессии.</summary>
public sealed class ProcessNode(ReportProcess process, IReadOnlyList<ProcessNode> children)
{
    public string Name => process.Name;

    public string Details
    {
        get
        {
            var parts = new List<string> { $"PID {process.Key.Pid}" };
            if (process.ExitCode is { } code)
            {
                parts.Add($"код {code}");
            }

            if (process.App is { } app)
            {
                parts.Add($"{app.AppName} ({SessionMarkdown.Class(app.Confidence)})");
            }

            return string.Join(" · ", parts);
        }
    }

    public string CommandLine => process.CommandLine ?? string.Empty;

    public IReadOnlyList<ProcessNode> Children { get; } = children;
}
