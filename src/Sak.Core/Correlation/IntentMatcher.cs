using Sak.Core.Processes;

namespace Sak.Core.Correlation;

/// <summary>Статус эффекта относительно команд агента (AGT-05).</summary>
public enum EffectStatus
{
    /// <summary>Следует из команды: файл инструмента записи или изменение в проекте во время команды.</summary>
    Declared,

    /// <summary>Произошло во время команды, но из неё явно не следует — требует внимания.</summary>
    Undeclared,

    /// <summary>Собственная служебная активность агента (его настройки, журналы).</summary>
    AgentInternal,

    /// <summary>Не попало ни в одну команду агента.</summary>
    NoIntent,
}

/// <summary>Эффект сессии и его связь с командой агента.</summary>
/// <param name="Intent">Номер команды в <see cref="DeclaredReport.Commands"/>; <c>null</c> — без команды.</param>
public sealed record EffectLink(string Kind, string Name, ChangeZone Zone, string What, int? Intent, EffectStatus Status, string Reason);

/// <summary>Команда агента и её эффекты.</summary>
public sealed record CommandEffects(AgentIntent Intent, DateTime StartUtc, DateTime EndUtc, IReadOnlyList<EffectLink> Effects)
{
    public int Undeclared => Effects.Count(e => e.Status == EffectStatus.Undeclared);
}

/// <summary>«Заявлено ↔ сделано» по сессии (AGT-05).</summary>
public sealed record DeclaredReport(IReadOnlyList<CommandEffects> Commands, IReadOnlyList<EffectLink> Effects)
{
    public static DeclaredReport Empty { get; } = new([], []);

    public IEnumerable<EffectLink> Undeclared => Effects.Where(e => e.Status == EffectStatus.Undeclared);
}

/// <summary>
/// Сопоставление команд агента с эффектами сессии (AGT-05).
/// </summary>
/// <remarks>
/// <para>Формальные правила (COR-07):</para>
/// <list type="number">
/// <item>Окно команды — от её хука «до» (PreToolUse) до первого хука «после» (PostToolUse) того же
/// инструмента с тем же параметром плюс 1 с на задержку событий; без «после» — до следующей
/// команды или конца сессии. Эффект относится к самой поздно начавшейся команде, в окно которой
/// попадает его первое событие.</item>
/// <item>Эффекты одного только корневого процесса (самого агента) вне файла его инструмента
/// записи — <b>служебная активность агента</b> (настройки, журналы): не помечаются.</item>
/// <item>Инструмент записи (Write, Edit, MultiEdit, NotebookEdit): эффект на его файле —
/// <b>заявлено</b>; на другом файле проекта — заявлено (вспомогательный файл); вне проекта —
/// <b>незаявленный</b>.</item>
/// <item>Команда оболочки (Bash, PowerShell) и прочие инструменты: эффект в проекте — заявлено;
/// эффект вне проекта, в реестре или в системных местах — заявлено, только если команда явно
/// называет объект (имя файла, значения, ключа, службы, пакета, переменной); иначе —
/// <b>незаявленный</b>.</item>
/// <item>Эффект вне окон всех команд — <b>вне команд агента</b>.</item>
/// </list>
/// </remarks>
public static class IntentMatcher
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(1);
    private static readonly string[] WriteTools = ["Write", "Edit", "MultiEdit", "NotebookEdit"];

    public static DeclaredReport Match(SessionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var commands = Windows(report);
        if (commands.Count == 0)
        {
            return DeclaredReport.Empty;
        }

        var root = report.Session.RootProcess;
        var effects = new List<(EffectLink Link, DateTime Time, IReadOnlyList<ProcessKey> Processes, string Token, string? Path)>();
        foreach (var f in report.Files)
        {
            effects.Add((new EffectLink("файл", f.Path, f.Zone, SessionMarkdown.Kind(f.Kind), null, EffectStatus.NoIntent, string.Empty), f.FirstUtc, f.Processes, Path.GetFileName(f.Path.TrimEnd('\\')), f.Path));
        }

        foreach (var n in report.Noisy)
        {
            effects.Add((new EffectLink("папка", n.Folder, n.Zone, $"сводка: {n.Files} файлов", null, EffectStatus.NoIntent, string.Empty), n.FirstUtc, [], Path.GetFileName(n.Folder), n.Folder));
        }

        foreach (var r in report.Registry)
        {
            var name = r.ValueName is { Length: > 0 } v ? $@"{r.KeyPath}\{v}" : r.KeyPath;
            effects.Add((new EffectLink("реестр", name, r.Zone, SessionMarkdown.Kind(r.Kind), null, EffectStatus.NoIntent, string.Empty), r.FirstUtc, r.Processes, r.ValueName is { Length: >= 3 } value ? value : LastSegment(r.KeyPath), null));
        }

        foreach (var s in report.SystemChanges)
        {
            effects.Add((new EffectLink(SessionMarkdown.SystemKind(s.Kind), s.Name, ChangeZone.System, SessionMarkdown.Change(s.Change), null, EffectStatus.NoIntent, string.Empty), s.TouchedUtc ?? DateTime.MinValue, s.Processes, SystemToken(s.Name), null));
        }

        var links = new List<EffectLink>();
        var byCommand = commands.Select(_ => new List<EffectLink>()).ToList();
        foreach (var (link, time, processes, token, path) in effects)
        {
            var index = commands.FindLastIndex(c => time >= c.Start && time <= c.End);
            EffectLink result;
            if (index < 0)
            {
                result = link with
                {
                    Status = processes.Count > 0 && processes.All(p => p == root) ? EffectStatus.AgentInternal : EffectStatus.NoIntent,
                    Reason = processes.Count > 0 && processes.All(p => p == root) ? "служебная активность агента" : "вне команд агента",
                };
            }
            else
            {
                var command = commands[index].Intent;
                var writeTool = WriteTools.Contains(command.Tool, StringComparer.OrdinalIgnoreCase);
                var ownFile = writeTool && path is not null && string.Equals(path, command.Summary, StringComparison.OrdinalIgnoreCase);
                var (status, reason) =
                    ownFile ? (EffectStatus.Declared, $"файл инструмента {command.Tool}")
                    : processes.Count > 0 && processes.All(p => p == root) ? (EffectStatus.AgentInternal, "служебная активность агента")
                    : link.Zone == ChangeZone.Project && link.Kind is "файл" or "папка" ? (EffectStatus.Declared, "изменение в проекте во время команды")
                    : Mentions(command.Summary, token) ? (EffectStatus.Declared, "команда явно называет объект")
                    : (EffectStatus.Undeclared, writeTool
                        ? $"инструмент {command.Tool} пишет {command.Summary}, а изменён другой объект вне проекта"
                        : "не следует явно из команды");
                result = link with { Intent = index, Status = status, Reason = reason };
                byCommand[index].Add(result);
            }

            links.Add(result);
        }

        return new DeclaredReport(
            [.. commands.Select((c, i) => new CommandEffects(c.Intent, c.Start, c.End, byCommand[i]))],
            links);
    }

    /// <summary>Окна команд: «до» … соответствующее «после» (+1 с) или следующая команда.</summary>
    internal static List<(AgentIntent Intent, DateTime Start, DateTime End)> Windows(SessionReport report)
    {
        var intents = report.Intents.OrderBy(i => i.TimeUtc).ToList();
        // Заблокированное действие не выполнялось — у него нет эффектов и нет окна.
        var pre = intents.Where(i => i.Phase == "pre" && !i.Blocked).ToList();
        var used = new HashSet<int>();
        var sessionEnd = report.Session.EndedUtc ?? DateTime.MaxValue;
        var windows = new List<(AgentIntent, DateTime, DateTime)>();
        for (var i = 0; i < pre.Count; i++)
        {
            var start = pre[i].TimeUtc;
            var postIndex = intents.FindIndex(p => p.Phase == "post" && p.TimeUtc >= start && !used.Contains(intents.IndexOf(p))
                && p.Tool == pre[i].Tool && p.Summary == pre[i].Summary);
            DateTime end;
            if (postIndex >= 0)
            {
                used.Add(postIndex);
                end = intents[postIndex].TimeUtc + Grace;
            }
            else
            {
                end = i + 1 < pre.Count ? pre[i + 1].TimeUtc : sessionEnd;
            }

            windows.Add((pre[i], start, end));
        }

        return windows;
    }

    /// <summary>Команда называет объект: его имя встречается в тексте команды (не короче 3 символов).</summary>
    internal static bool Mentions(string command, string token) =>
        token.Length >= 3 && command.Contains(token, StringComparison.OrdinalIgnoreCase);

    private static string LastSegment(string path) => path.TrimEnd('\\').Split('\\')[^1];

    /// <summary>Имя системного объекта для поиска в команде: значение, служба, пакет, задача.</summary>
    private static string SystemToken(string name)
    {
        var last = LastSegment(name);
        if (name.StartsWith("npm -g ", StringComparison.Ordinal))
        {
            return name["npm -g ".Length..].Split('/')[^1];
        }

        return last.StartsWith("Служба ", StringComparison.Ordinal) ? last["Служба ".Length..] : last;
    }
}
