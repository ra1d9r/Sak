using System.Globalization;
using System.Text;
using Sak.Core.Processes;
using Sak.Core.Sessions;
using Sak.Core.SystemState;

namespace Sak.Core.Correlation;

/// <summary>Отчёт по сессии в Markdown (AGT-07): сводка, команды агента, процессы, изменения по зонам.</summary>
public static class SessionMarkdown
{
    private const int MaxTemporary = 30;

    public static string Render(SessionReport report, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        zone ??= TimeZoneInfo.Local;
        var s = report.Session;
        var names = report.Processes.ToDictionary(p => p.Key, p => p.Name);
        var md = new StringBuilder();
        string Time(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, zone).ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        md.AppendLine(CultureInfo.InvariantCulture, $"# Сессия Sak: {Escape(s.Command)}");
        md.AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"- **Программа:** {Escape(s.Program)} ({Launch(s.LaunchMethod)})");
        md.AppendLine(CultureInfo.InvariantCulture, $"- **Рабочий каталог:** `{s.WorkingDirectory}`");
        md.AppendLine(CultureInfo.InvariantCulture, $"- **Начало:** {Time(s.StartedUtc)}");
        md.AppendLine(CultureInfo.InvariantCulture, $"- **Окончание:** {(s.EndedUtc is { } end ? Time(end) : "идёт")}");
        md.AppendLine(CultureInfo.InvariantCulture, $"- **Статус:** {Status(s)}");
        md.AppendLine(CultureInfo.InvariantCulture, $"- **Идентификатор:** `{s.Id}`");
        md.AppendLine();
        if (report.EventsLost > 0)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"> ⚠ За время сессии ETW потерял {report.EventsLost} событий: отчёт может быть неполным.");
            md.AppendLine();
        }

        if (s.Status == SessionStatus.Interrupted)
        {
            md.AppendLine("> ⚠ Сессия прервана (служба остановилась раньше программы): события после остановки не записаны.");
            md.AppendLine();
        }

        foreach (var note in report.Notes)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"> ⚠ Снимок системы неполный: {Escape(note)}.");
            md.AppendLine();
        }

        if (report.Alerts.Count > 0)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"## ⚠ Чувствительные зоны ({report.Alerts.Count})");
            md.AppendLine();
            md.AppendLine("| Уровень | Правило | Событие |");
            md.AppendLine("|---|---|---|");
            foreach (var alert in report.Alerts)
            {
                var level = alert.Severity == AlertSeverity.Critical ? "**критично**" : "внимание";
                md.AppendLine(CultureInfo.InvariantCulture, $"| {level} | {Escape(alert.Title)} | {Escape(SensitiveRules.Describe(alert, zone))} |");
            }

            md.AppendLine();
        }

        md.AppendLine("## Сводка");
        md.AppendLine();
        md.AppendLine("| | Проект | Вне проекта | Система |");
        md.AppendLine("|---|---:|---:|---:|");
        md.AppendLine(CultureInfo.InvariantCulture, $"| Файлы | {Count(report.Files, ChangeZone.Project)} | {Count(report.Files, ChangeZone.Outside)} | {Count(report.Files, ChangeZone.System)} |");
        md.AppendLine(CultureInfo.InvariantCulture, $"| Реестр | — | {report.Registry.Count(r => r.Zone == ChangeZone.Outside)} | {report.Registry.Count(r => r.Zone == ChangeZone.System)} |");
        md.AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"Системных изменений (автозапуск, службы, задачи, переменные окружения, пакеты): {report.SystemChanges.Count}.");
        md.AppendLine(CultureInfo.InvariantCulture, $"Процессов: {report.Processes.Count}. Команд агента: {report.Intents.Count(i => i.Phase is "pre" or "prompt")}. Временных файлов: {report.TemporaryFiles.Count}. Шумных папок: {report.Noisy.Count} ({report.Noisy.Sum(n => n.Files)} файлов).");
        md.AppendLine();

        if (report.Intents.Count > 0)
        {
            var declared = report.Declared;
            var undeclared = declared.Undeclared.ToList();
            md.AppendLine("## Заявлено ↔ сделано");
            md.AppendLine();
            md.AppendLine(undeclared.Count == 0
                ? "Незаявленных эффектов нет: все изменения следуют из команд агента."
                : $"⚠ **Незаявленных эффектов: {undeclared.Count}** — изменения, которые не следуют явно из команд агента.");
            md.AppendLine();
            if (undeclared.Count > 0)
            {
                md.AppendLine("| Команда | Эффект | Что | Почему незаявленный |");
                md.AppendLine("|---|---|---|---|");
                foreach (var e in undeclared)
                {
                    var command = e.Intent is { } i ? declared.Commands[i].Intent : null;
                    md.AppendLine(CultureInfo.InvariantCulture, $"| {Code(command is null ? string.Empty : $"{command.Tool}: {Shorten(command.Summary, 80)}")} | {Code(e.Name)} | {Escape(e.What)} | {Escape(e.Reason)} |");
                }

                md.AppendLine();
            }

            md.AppendLine("### Команды агента");
            md.AppendLine();
            md.AppendLine("| Время | Инструмент | Что | Эффектов | Незаявленных |");
            md.AppendLine("|---|---|---|---:|---:|");
            var effectsOf = declared.Commands.GroupBy(c => c.Intent).ToDictionary(g => g.Key, g => g.First());
            foreach (var intent in report.Intents.Where(i => i.Phase is "pre" or "prompt"))
            {
                var tool = intent.Phase == "prompt" ? "запрос пользователя" : intent.Blocked ? $"⛔ {intent.Tool} (заблокировано)" : intent.Tool;
                var (count, bad) = effectsOf.TryGetValue(intent, out var c) ? (c.Effects.Count.ToString(CultureInfo.InvariantCulture), c.Undeclared > 0 ? $"⚠ {c.Undeclared}" : "0") : ("", "");
                md.AppendLine(CultureInfo.InvariantCulture, $"| {Time(intent.TimeUtc)} | {Escape(tool)} | {Code(intent.Summary)} | {count} | {bad} |");
            }

            md.AppendLine();
        }

        if (report.SystemChanges.Count > 0)
        {
            md.AppendLine("## Системные изменения");
            md.AppendLine();
            md.AppendLine("| Вид | Объект | Что | Было | Стало | Класс | Процесс |");
            md.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var c in report.SystemChanges)
            {
                md.AppendLine(CultureInfo.InvariantCulture, $"| {SystemKind(c.Kind)} | {Code(c.Name)} | {Change(c.Change)} | {Code(Shorten(c.Before ?? string.Empty, 120))} | {Code(Shorten(c.After ?? string.Empty, 120))} | {Class(c.Confidence)} | {Processes(c.Processes, names)} |");
            }

            md.AppendLine();
        }

        md.AppendLine("## Процессы");
        md.AppendLine();
        AppendTree(md, report.Processes);
        md.AppendLine();

        foreach (var (zoneOf, title) in new[] { (ChangeZone.Project, "В рабочем каталоге"), (ChangeZone.Outside, "Вне рабочего каталога"), (ChangeZone.System, "Система") })
        {
            var files = report.Files.Where(f => f.Zone == zoneOf).ToList();
            var registry = report.Registry.Where(r => r.Zone == zoneOf).ToList();
            var noisy = report.Noisy.Where(n => n.Zone == zoneOf).ToList();
            md.AppendLine(CultureInfo.InvariantCulture, $"## {title}");
            md.AppendLine();
            if (files.Count + registry.Count + noisy.Count == 0)
            {
                md.AppendLine("Изменений нет.");
                md.AppendLine();
                continue;
            }

            if (files.Count > 0)
            {
                md.AppendLine("| Файл | Что | Класс | Процесс |");
                md.AppendLine("|---|---|---|---|");
                foreach (var f in files)
                {
                    var path = f.Kind == FileChangeKind.Renamed && f.Counterpart is { } other ? $"{f.Path} ↔ {other}" : f.Path;
                    md.AppendLine(CultureInfo.InvariantCulture, $"| {Code(path)} | {Kind(f.Kind)} | {Class(f.Confidence)} | {Processes(f.Processes, names)} |");
                }

                md.AppendLine();
            }

            if (noisy.Count > 0)
            {
                md.AppendLine("Шумные папки (сводкой, FS-04):");
                md.AppendLine();
                md.AppendLine("| Папка | Файлов | Создано | Изменено | Переименовано | Удалено | Процессы |");
                md.AppendLine("|---|---:|---:|---:|---:|---:|---|");
                foreach (var n in noisy)
                {
                    md.AppendLine(CultureInfo.InvariantCulture, $"| {Code(n.Folder)} | {n.Files} | {n.Creates} | {n.Writes} | {n.Renames} | {n.Deletes} | {Escape(string.Join(", ", n.Processes))} |");
                }

                md.AppendLine();
            }

            if (registry.Count > 0)
            {
                md.AppendLine("| Ключ реестра | Значение | Что | Класс | Процесс |");
                md.AppendLine("|---|---|---|---|---|");
                foreach (var r in registry)
                {
                    md.AppendLine(CultureInfo.InvariantCulture, $"| {Code(r.KeyPath)} | {Code(r.ValueName ?? string.Empty)} | {Kind(r.Kind)} | {Class(r.Confidence)} | {Processes(r.Processes, names)} |");
                }

                md.AppendLine();
            }
        }

        if (report.TemporaryFiles.Count > 0)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"## Временные файлы ({report.TemporaryFiles.Count})");
            md.AppendLine();
            md.AppendLine("Созданы в сессии и удалены или переименованы в другие файлы.");
            md.AppendLine();
            foreach (var t in report.TemporaryFiles.Take(MaxTemporary))
            {
                md.AppendLine(CultureInfo.InvariantCulture, $"- {Code(t.Path)}{(t.Counterpart is { } to ? $" → {Code(to)}" : string.Empty)}");
            }

            if (report.TemporaryFiles.Count > MaxTemporary)
            {
                md.AppendLine(CultureInfo.InvariantCulture, $"- … и ещё {report.TemporaryFiles.Count - MaxTemporary}");
            }

            md.AppendLine();
        }

        md.AppendLine("## Классы достоверности");
        md.AppendLine();
        md.AppendLine("- **подтверждено** — объект создан процессом сессии во время наблюдения;");
        md.AppendLine("- **наблюдалось** — процесс сессии изменял объект, но создан он до сессии или не ею;");
        md.AppendLine("- **предполагается** — связь выведена косвенно (имя, расположение).");
        md.AppendLine();
        md.AppendLine("Вне периодов наблюдения история неполная. Отчёт создан Sak.");
        return md.ToString();
    }

    private static void AppendTree(StringBuilder md, IReadOnlyList<ReportProcess> processes)
    {
        var keys = processes.Select(p => p.Key).ToHashSet();
        var children = processes.Where(p => p.Parent is { } parent && keys.Contains(parent)).ToLookup(p => p.Parent!.Value);
        void Walk(ReportProcess process, int depth)
        {
            var app = process.App is { } link ? $" — {Escape(link.AppName)} ({Class(link.Confidence)})" : string.Empty;
            var exit = process.ExitCode is { } code ? $", код {code}" : string.Empty;
            var command = string.IsNullOrEmpty(process.CommandLine) ? string.Empty : $" {Code(Shorten(process.CommandLine, 160))}";
            md.AppendLine(CultureInfo.InvariantCulture, $"{new string(' ', depth * 2)}- **{Escape(process.Name)}** [{process.Key.Pid}{exit}]{app}{command}");
            foreach (var child in children[process.Key].OrderBy(c => c.Key.CreatedUtc))
            {
                Walk(child, depth + 1);
            }
        }

        foreach (var root in processes.Where(p => p.Parent is not { } parent || !keys.Contains(parent)).OrderBy(p => p.Key.CreatedUtc))
        {
            Walk(root, 0);
        }
    }

    public static string Class(Confidence confidence) => confidence switch
    {
        Confidence.Confirmed => "подтверждено",
        Confidence.Observed => "наблюдалось",
        _ => "предполагается",
    };

    public static string Kind(FileChangeKind kind) => kind switch
    {
        FileChangeKind.Created => "создан",
        FileChangeKind.Written => "записан",
        FileChangeKind.Modified => "изменён",
        FileChangeKind.Deleted => "удалён",
        FileChangeKind.Renamed => "переименован",
        _ => "временный",
    };

    public static string Kind(RegistryChangeKind kind) => kind switch
    {
        RegistryChangeKind.KeyCreated => "ключ создан",
        RegistryChangeKind.KeyDeleted => "ключ удалён",
        RegistryChangeKind.ValueSet => "значение записано",
        _ => "значение удалено",
    };

    public static string SystemKind(SystemObjectKind kind) => kind switch
    {
        SystemObjectKind.Autorun => "автозапуск",
        SystemObjectKind.Service => "служба",
        SystemObjectKind.ScheduledTask => "задача планировщика",
        SystemObjectKind.Environment => "переменная окружения",
        _ => "глобальный пакет",
    };

    public static string Change(SystemChangeKind kind) => kind switch
    {
        SystemChangeKind.Added => "добавлено",
        SystemChangeKind.Removed => "удалено",
        _ => "изменено",
    };

    public static string Status(Session s) => s.Status switch
    {
        SessionStatus.Running => "идёт",
        SessionStatus.Completed => s.ExitCode is { } code ? $"завершена, код {code}" : "завершена",
        _ => "прервана",
    };

    private static string Launch(LaunchMethod method) => method switch
    {
        LaunchMethod.Cli => "sak run",
        LaunchMethod.Window => "кнопка в окне",
        _ => "подключение",
    };

    private static int Count(IEnumerable<FileChange> files, ChangeZone zone) => files.Count(f => f.Zone == zone);

    private static string Processes(IEnumerable<ProcessKey> keys, Dictionary<ProcessKey, string> names) =>
        Escape(string.Join(", ", keys.Select(k => names.TryGetValue(k, out var name) ? name : $"PID {k.Pid}").Distinct()));

    private static string Code(string text) => text.Length == 0 ? string.Empty : $"`{text.Replace('`', '\'').Replace("|", "\\|", StringComparison.Ordinal)}`";

    private static string Escape(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string Shorten(string text, int max) => text.Length <= max ? text : string.Concat(text.AsSpan(0, max), "…");
}
