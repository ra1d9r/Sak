using System.Text.RegularExpressions;

namespace Sak.Core.Correlation;

/// <summary>Решение политики по действию агента: блокировать ли и почему (AGT-13).</summary>
public sealed record HookVerdict(bool Block, string Rule, string Reason)
{
    public static HookVerdict Allow { get; } = new(false, string.Empty, string.Empty);
}

/// <summary>
/// Блокировка действий агента, нарушающих правила чувствительных зон, до их выполнения (AGT-13).
/// </summary>
/// <remarks>
/// <para>Проверяются параметры инструмента в хуке PreToolUse — текст команды оболочки или путь
/// файла. Это предсказание, а не наблюдение: поэтому блокируются только явные случаи, а итог
/// всё равно сверяется по событиям (AGT-06).</para>
/// <para>Правила (COR-07):</para>
/// <list type="bullet">
/// <item><b>secrets</b> — любое обращение (в том числе чтение) к ключам SSH, учётным данным
/// (<c>.aws\credentials</c>, <c>.git-credentials</c>, <c>.kube\config</c>, Credentials Windows),
/// паролям браузеров (<c>Login Data</c>).</item>
/// <item><b>path</b> — постоянное изменение PATH: <c>setx PATH</c>,
/// <c>SetEnvironmentVariable('Path', …, User|Machine)</c>, <c>reg add …\Environment … Path</c>.
/// Изменение <c>$env:Path</c> в текущем процессе не блокируется — оно не переживает команду.</item>
/// <item><b>autorun</b> — ключи Run / RunOnce, папка «Автозагрузка», задачи планировщика
/// (<c>schtasks /create</c>, <c>Register-ScheduledTask</c>), службы (<c>sc create|config</c>,
/// <c>New-Service</c>).</item>
/// <item><b>firewall</b> — <c>netsh advfirewall</c>, <c>New-NetFirewallRule</c>, <c>Set-NetFirewall*</c>.</item>
/// <item><b>elevation</b> — <c>-Verb RunAs</c>, <c>runas</c>, <c>sudo</c>, <c>gsudo</c>.</item>
/// <item><b>delete-outside</b> — рекурсивное удаление (<c>rm -r</c>, <c>Remove-Item -Recurse</c>,
/// <c>rd /s</c>, <c>del /s</c>) абсолютного пути или домашней папки вне рабочего каталога.</item>
/// <item><b>system-write</b> — инструмент записи в папку Windows, Program Files, папку задач
/// или «Автозагрузку».</item>
/// </list>
/// <para>Разделители путей — и <c>\</c>, и <c>/</c> (Git Bash); ключи команд (<c>/create</c>) не трогаются.</para>
/// </remarks>
public static partial class HookPolicy
{
    private static readonly string[] WriteTools = ["Write", "Edit", "MultiEdit", "NotebookEdit"];
    private static readonly string[] ReadTools = ["Read", "Grep", "Glob"];

    /// <param name="tool">Инструмент агента: Bash, PowerShell, Write, Read, …</param>
    /// <param name="command">Текст команды для оболочки; для файловых инструментов — путь (и шаблон).</param>
    /// <param name="workingDirectory">Рабочий каталог агента.</param>
    public static HookVerdict Evaluate(string tool, string command, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(command);
        var text = Expand(command);

        if (Secrets().IsMatch(text))
        {
            return Deny("secrets", "обращение к ключам SSH или учётным данным запрещено правилами чувствительных зон Sak");
        }

        if (WriteTools.Contains(tool, StringComparer.OrdinalIgnoreCase))
        {
            return SystemWrite().IsMatch(text)
                ? Deny("system-write", "запись в системную папку, «Автозагрузку» или папку задач запрещена правилами Sak")
                : HookVerdict.Allow;
        }

        if (ReadTools.Contains(tool, StringComparer.OrdinalIgnoreCase))
        {
            return HookVerdict.Allow;
        }

        if (PersistentPath().IsMatch(text))
        {
            return Deny("path", "постоянное изменение PATH запрещено правилами Sak; при необходимости меняйте PATH только для текущей команды");
        }

        if (Autorun().IsMatch(text))
        {
            return Deny("autorun", "добавление в автозапуск, задачи планировщика или службы запрещено правилами Sak");
        }

        if (Firewall().IsMatch(text))
        {
            return Deny("firewall", "изменение правил брандмауэра запрещено правилами Sak");
        }

        if (Elevation().IsMatch(text))
        {
            return Deny("elevation", "запуск с повышенными правами запрещён правилами Sak");
        }

        if (RecursiveDelete().IsMatch(text) && DeletesOutside(text, workingDirectory))
        {
            return Deny("delete-outside", "рекурсивное удаление вне рабочего каталога запрещено правилами Sak");
        }

        return HookVerdict.Allow;
    }

    /// <summary>Сообщение агенту об отказе: причина и как поступить.</summary>
    public static string Message(HookVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return $"Sak заблокировал действие ({verdict.Rule}): {verdict.Reason}. Если действие действительно нужно, попросите пользователя выполнить его вручную.";
    }

    private static HookVerdict Deny(string rule, string reason) => new(true, rule, reason);

    /// <summary>Домашняя папка в формах <c>%USERPROFILE%</c>, <c>$HOME</c>, <c>$env:USERPROFILE</c> → путь.</summary>
    private static string Expand(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return text
            .Replace("%USERPROFILE%", home, StringComparison.OrdinalIgnoreCase)
            .Replace("$env:USERPROFILE", home, StringComparison.OrdinalIgnoreCase)
            .Replace("$HOME", home, StringComparison.Ordinal);
    }

    /// <summary>Есть ли среди аргументов удаления абсолютный путь или домашняя папка вне рабочего каталога.</summary>
    private static bool DeletesOutside(string text, string workingDirectory)
    {
        var project = ChangeZones.WithSeparator(workingDirectory.Replace('/', '\\'));
        foreach (Match m in AbsolutePath().Matches(text))
        {
            var path = m.Value.Trim('"', '\'').Replace('/', '\\');
            if (path.StartsWith('~'))
            {
                return true;
            }

            // Пути Git Bash: \c\Users\… → C:\Users\…
            if (path.Length > 2 && path[0] == '\\' && char.IsLetter(path[1]) && path[2] == '\\')
            {
                path = $"{path[1]}:{path[2..]}";
            }

            if (path == "\\" || !ChangeZones.IsUnder(path, project))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"[\\/]\.ssh([\\/]|\b)|\bid_(rsa|ed25519|ecdsa|dsa)\b|[\\/]\.aws[\\/]credentials|\.git-credentials|[\\/]\.kube[\\/]config|[\\/]Login Data\b|[\\/]Microsoft[\\/](Credentials|Protect|Vault)[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex Secrets();

    [GeneratedRegex(@"\bsetx(\.exe)?\s+(/m\s+)?""?path\b|SetEnvironmentVariable\(\s*['""]path['""][^)]*(User|Machine)|\breg(\.exe)?\s+add\s+\S*[\\/]Environment\b.*\bpath\b", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PersistentPath();

    [GeneratedRegex(@"[\\/]CurrentVersion[\\/]Run(Once)?\b|[\\/]Start Menu[\\/]Programs[\\/]Startup[\\/]|\bschtasks(\.exe)?\s+/create\b|\bRegister-ScheduledTask\b|\bNew-ScheduledTask\b|\bsc(\.exe)?\s+(create|config)\b|\bNew-Service\b", RegexOptions.IgnoreCase)]
    private static partial Regex Autorun();

    [GeneratedRegex(@"\bnetsh(\.exe)?\s+(advfirewall|firewall)\b|\bNew-NetFirewallRule\b|\bSet-NetFirewall\w*\b|\bRemove-NetFirewallRule\b", RegexOptions.IgnoreCase)]
    private static partial Regex Firewall();

    [GeneratedRegex(@"-Verb\s+['""]?RunAs\b|\brunas(\.exe)?\s|\bg?sudo\s", RegexOptions.IgnoreCase)]
    private static partial Regex Elevation();

    [GeneratedRegex(@"\brm\s+(-\w*r\w*|--recursive)\b|\bRemove-Item\b.*-Recurse\b|\b(rd|rmdir)\s+/s\b|\bdel\s+(/\w\s+)*/s\b", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex RecursiveDelete();

    [GeneratedRegex(@"(?<=^|\s|['""])(~([\\/]|(?=\s|$))|[A-Za-z]:[\\/][^\s'""]*|[\\/][a-z][\\/][^\s'""]*|[\\/](?=\s|$))", RegexOptions.IgnoreCase)]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"^[A-Za-z]:[\\/]Windows[\\/]|^[A-Za-z]:[\\/]Program Files( \(x86\))?[\\/]|[\\/]System32[\\/]Tasks[\\/]|[\\/]Start Menu[\\/]Programs[\\/]Startup[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex SystemWrite();
}
