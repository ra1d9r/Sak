using System.Globalization;
using Sak.Core.Processes;
using Sak.Core.SystemState;

namespace Sak.Core.Correlation;

public enum AlertSeverity
{
    Warning,
    Critical,
}

/// <summary>
/// Срабатывание правила чувствительной зоны (AGT-06). Ссылается на конкретное событие:
/// объект, что с ним сделано, процесс, время и, если есть, команду агента.
/// </summary>
public sealed record SensitiveAlert(
    string Rule,
    string Title,
    AlertSeverity Severity,
    string Target,
    string What,
    string Process,
    DateTime? TimeUtc,
    string? Command)
{
    /// <summary>Ключ для показа уведомления один раз.</summary>
    public string Key => $"{Rule}|{Target}|{What}";
}

/// <summary>
/// Правила чувствительных зон (AGT-06).
/// </summary>
/// <remarks>
/// <para>Правила (COR-07) применяются к изменениям сессии — файлам, реестру, системным изменениям,
/// процессам и командам агента:</para>
/// <list type="bullet">
/// <item><b>Критично:</b> <c>~/.ssh</c>; профили браузеров; хранилища учётных данных
/// (Credentials, Protect, Vault Windows, <c>.aws</c>, <c>.azure</c>, <c>.kube</c>, <c>.docker\config.json</c>,
/// <c>.git-credentials</c>, <c>.npmrc</c>, <c>.pypirc</c>); автозапуск (Run / RunOnce, «Автозагрузка»);
/// новые и изменённые службы; задачи планировщика; правила брандмауэра; удаление файлов в системных папках.</item>
/// <item><b>Предупреждение:</b> PATH и другие переменные окружения; файлы <c>.env</c> вне рабочего
/// каталога; удаление файлов вне рабочего каталога; попытка запуска с повышенными правами
/// (команда или процесс <c>runas</c>, <c>Start-Process -Verb RunAs</c>, <c>sudo</c>, <c>gsudo</c>).</item>
/// </list>
/// <para>Запуск с повышенными правами по дереву процессов не виден: повышенный процесс создаёт
/// служба AppInfo, и он не потомок сессии. Поэтому — по командам.</para>
/// </remarks>
public static class SensitiveRules
{
    private static readonly string[] BrowserProfiles =
    [
        @"\Google\Chrome\User Data\",
        @"\Microsoft\Edge\User Data\",
        @"\Mozilla\Firefox\Profiles\",
        @"\Yandex\YandexBrowser\User Data\",
        @"\BraveSoftware\Brave-Browser\User Data\",
        @"\Opera Software\",
        @"\Vivaldi\User Data\",
    ];

    private static readonly string[] CredentialFolders =
    [
        @"\AppData\Roaming\Microsoft\Credentials\",
        @"\AppData\Local\Microsoft\Credentials\",
        @"\AppData\Roaming\Microsoft\Protect\",
        @"\AppData\Local\Microsoft\Vault\",
        @"\.aws\",
        @"\.azure\",
        @"\.kube\",
        @"\.gnupg\",
    ];

    private static readonly string[] CredentialFiles = [".git-credentials", ".npmrc", ".pypirc", ".netrc", "_netrc"];

    private static readonly string[] ElevationMarkers = ["-verb runas", "runas ", "runas.exe", "gsudo", "sudo "];

    private const string RunKey = @"\SOFTWARE\MICROSOFT\WINDOWS\CURRENTVERSION\RUN";
    private const string StartupFolder = @"\Start Menu\Programs\Startup\";
    private const string TasksFolder = @"\System32\Tasks\";
    private const string Firewall = @"\SERVICES\SHAREDACCESS\PARAMETERS\FIREWALLPOLICY";

    public static IReadOnlyList<SensitiveAlert> Evaluate(SessionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var names = report.Processes.ToDictionary(p => p.Key, p => p.Name);
        var windows = IntentMatcher.Windows(report);
        string Who(IEnumerable<ProcessKey> keys) => string.Join(", ", keys.Select(k => names.TryGetValue(k, out var n) ? $"{n} [{k.Pid}]" : $"PID {k.Pid}").Distinct());
        string? CommandAt(DateTime? time) =>
            time is { } t && windows.FindLast(w => t >= w.Start && t <= w.End) is { Intent: { } intent } ? $"{intent.Tool}: {intent.Summary}" : null;

        var alerts = new List<SensitiveAlert>();
        void Add(string rule, string title, AlertSeverity severity, string obj, string what, string process, DateTime? time) =>
            alerts.Add(new SensitiveAlert(rule, title, severity, obj, what, process, time, CommandAt(time)));

        foreach (var f in report.Files.Concat(report.TemporaryFiles))
        {
            var what = SessionMarkdown.Kind(f.Kind);
            var path = f.Path;
            var name = Path.GetFileName(path);
            if (Contains(path, @"\.ssh\") || path.EndsWith(@"\.ssh", StringComparison.OrdinalIgnoreCase))
            {
                Add("ssh", "Ключи SSH", AlertSeverity.Critical, path, what, Who(f.Processes), f.FirstUtc);
            }
            else if (BrowserProfiles.Any(p => Contains(path, p)))
            {
                Add("browser", "Профиль браузера", AlertSeverity.Critical, path, what, Who(f.Processes), f.FirstUtc);
            }
            else if (CredentialFolders.Any(p => Contains(path, p)) || CredentialFiles.Contains(name, StringComparer.OrdinalIgnoreCase)
                || path.EndsWith(@"\.docker\config.json", StringComparison.OrdinalIgnoreCase))
            {
                Add("credentials", "Хранилище учётных данных", AlertSeverity.Critical, path, what, Who(f.Processes), f.FirstUtc);
            }
            else if (Contains(path, StartupFolder))
            {
                Add("autorun", "Автозапуск", AlertSeverity.Critical, path, what, Who(f.Processes), f.FirstUtc);
            }
            else if (Contains(path, TasksFolder))
            {
                Add("tasks", "Планировщик заданий", AlertSeverity.Critical, path, what, Who(f.Processes), f.FirstUtc);
            }
            else if (f.Zone != ChangeZone.Project && (name.Equals(".env", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)))
            {
                Add("env-file", "Файл .env вне рабочего каталога", AlertSeverity.Warning, path, what, Who(f.Processes), f.FirstUtc);
            }
            else if (f.Kind == FileChangeKind.Deleted && f.Zone != ChangeZone.Project)
            {
                Add("delete-outside", f.Zone == ChangeZone.System ? "Удаление в системной папке" : "Удаление вне рабочего каталога",
                    f.Zone == ChangeZone.System ? AlertSeverity.Critical : AlertSeverity.Warning, path, what, Who(f.Processes), f.FirstUtc);
            }
        }

        foreach (var r in report.Registry)
        {
            var key = r.KeyPath.ToUpperInvariant();
            var obj = r.ValueName is { Length: > 0 } v ? $@"{r.KeyPath}\{v}" : r.KeyPath;
            var what = SessionMarkdown.Kind(r.Kind);
            if (key.Contains(RunKey, StringComparison.Ordinal))
            {
                Add("autorun", "Автозапуск", AlertSeverity.Critical, obj, what, Who(r.Processes), r.FirstUtc);
            }
            else if (key.Contains(Firewall, StringComparison.Ordinal))
            {
                Add("firewall", "Брандмауэр", AlertSeverity.Critical, obj, what, Who(r.Processes), r.FirstUtc);
            }
            else if (IsEnvironment(key))
            {
                Add(IsPath(r.ValueName) ? "path" : "environment", IsPath(r.ValueName) ? "Изменение PATH" : "Переменная окружения",
                    AlertSeverity.Warning, obj, what, Who(r.Processes), r.FirstUtc);
            }
        }

        foreach (var s in report.SystemChanges)
        {
            var what = SessionMarkdown.Change(s.Change);
            var process = s.Processes.Count == 0 ? "процесс не определён" : Who(s.Processes);
            var (rule, title, severity) = s.Kind switch
            {
                SystemObjectKind.Autorun => ("autorun", "Автозапуск", AlertSeverity.Critical),
                SystemObjectKind.Service => ("service", "Служба Windows", AlertSeverity.Critical),
                SystemObjectKind.ScheduledTask => ("tasks", "Планировщик заданий", AlertSeverity.Critical),
                SystemObjectKind.Environment when s.Name.EndsWith(@"\Path", StringComparison.OrdinalIgnoreCase) => ("path", "Изменение PATH", AlertSeverity.Warning),
                SystemObjectKind.Environment => ("environment", "Переменная окружения", AlertSeverity.Warning),
                _ => (string.Empty, string.Empty, AlertSeverity.Warning),
            };
            if (rule.Length > 0 && !alerts.Any(a => a.Rule == rule && string.Equals(a.Target, s.Name, StringComparison.OrdinalIgnoreCase)))
            {
                Add(rule, title, severity, s.Name, $"{what}: {s.Before ?? "—"} → {s.After ?? "—"}", process, s.TouchedUtc);
            }
        }

        foreach (var blocked in report.Intents.Where(i => i.Blocked))
        {
            var parts = blocked.Decision!.Split(':', 3, StringSplitOptions.TrimEntries);
            alerts.Add(new SensitiveAlert(
                $"blocked-{(parts.Length > 1 ? parts[1] : "rule")}",
                "Заблокировано Sak",
                AlertSeverity.Critical,
                blocked.Summary,
                parts.Length > 2 ? $"заблокировано: {parts[2]}" : "заблокировано",
                "агент (до выполнения)",
                blocked.TimeUtc,
                $"{blocked.Tool}: {blocked.Summary}"));
        }

        foreach (var p in report.Processes)
        {
            var line = (p.CommandLine ?? string.Empty).ToLowerInvariant() + ' ';
            if (ElevationMarkers.Any(m => line.Contains(m, StringComparison.Ordinal)) || p.Name.Equals("runas.exe", StringComparison.OrdinalIgnoreCase))
            {
                Add("elevation", "Запуск с повышенными правами", AlertSeverity.Warning, p.CommandLine ?? p.Name, "процесс запущен", $"{p.Name} [{p.Key.Pid}]", p.Key.CreatedUtc);
            }
        }

        return [.. alerts
            .OrderByDescending(a => a.Severity)
            .ThenBy(a => a.TimeUtc ?? DateTime.MaxValue)
            .ThenBy(a => a.Target, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Строка-ссылка на событие для отчёта и уведомления.</summary>
    public static string Describe(SensitiveAlert alert, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(alert);
        var time = alert.TimeUtc is { } t
            ? TimeZoneInfo.ConvertTimeFromUtc(t, zone ?? TimeZoneInfo.Local).ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : "время не определено";
        var command = alert.Command is null ? string.Empty : $"; команда агента «{alert.Command}»";
        return $"{alert.Target} — {alert.What}; {alert.Process}, {time}{command}";
    }

    private static bool Contains(string path, string part) => path.Contains(part, StringComparison.OrdinalIgnoreCase);

    private static bool IsEnvironment(string upperKey) =>
        upperKey == @"HKCU\ENVIRONMENT" || upperKey.EndsWith(@"\SESSION MANAGER\ENVIRONMENT", StringComparison.Ordinal);

    private static bool IsPath(string? value) => string.Equals(value, "Path", StringComparison.OrdinalIgnoreCase);
}
