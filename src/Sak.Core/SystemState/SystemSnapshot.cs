namespace Sak.Core.SystemState;

/// <summary>Вид системного объекта (SYS-02, SYS-04).</summary>
public enum SystemObjectKind
{
    /// <summary>Автозапуск: значения <c>Run</c> / <c>RunOnce</c>, файлы папок «Автозагрузка».</summary>
    Autorun,

    /// <summary>Служба Windows.</summary>
    Service,

    /// <summary>Задача планировщика.</summary>
    ScheduledTask,

    /// <summary>Переменная окружения пользователя или системы (в том числе PATH).</summary>
    Environment,

    /// <summary>Глобально установленный пакет (npm -g).</summary>
    GlobalPackage,
}

/// <summary>Системный объект в снимке.</summary>
/// <param name="Name">Уникальное имя для сравнения и показа: <c>HKCU\…\Run\OneDrive</c>, <c>Служба: Sak</c>, …</param>
/// <param name="Value">Что запускается или чему равно: команда, путь службы, значение переменной, версия пакета.</param>
/// <param name="RegistryKey">Ключ реестра объекта, если он в реестре (для сопоставления с событиями сессии).</param>
/// <param name="RegistryValue">Имя значения в ключе; <c>null</c> — объект — весь ключ.</param>
/// <param name="FilePath">Файл или папка объекта, если он в файловой системе.</param>
public sealed record SystemObject(
    SystemObjectKind Kind,
    string Name,
    string Value,
    string? RegistryKey = null,
    string? RegistryValue = null,
    string? FilePath = null);

/// <summary>
/// Снимок системных мест (SYS-05): автозапуск, службы, задачи, переменные окружения,
/// глобальные пакеты. Сессия получает снимок в начале и в конце; разница — системные изменения.
/// </summary>
/// <param name="Problems">Что не удалось прочитать (UI-06): снимок может быть неполным.</param>
public sealed record SystemSnapshot(DateTime TakenUtc, IReadOnlyList<SystemObject> Objects, IReadOnlyList<string> Problems)
{
    /// <summary>Изменения от <paramref name="before"/> к <paramref name="after"/>.</summary>
    public static IReadOnlyList<SystemChange> Compare(SystemSnapshot before, SystemSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var old = Index(before.Objects);
        var now = Index(after.Objects);
        var changes = new List<SystemChange>();
        foreach (var (name, item) in now)
        {
            if (!old.TryGetValue(name, out var was))
            {
                changes.Add(new SystemChange(item, SystemChangeKind.Added, null, item.Value));
            }
            else if (!string.Equals(was.Value, item.Value, StringComparison.Ordinal))
            {
                changes.Add(new SystemChange(item, SystemChangeKind.Changed, was.Value, item.Value));
            }
        }

        foreach (var (name, item) in old)
        {
            if (!now.ContainsKey(name))
            {
                changes.Add(new SystemChange(item, SystemChangeKind.Removed, item.Value, null));
            }
        }

        return [.. changes.OrderBy(c => c.Item.Kind).ThenBy(c => c.Item.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static Dictionary<string, SystemObject> Index(IEnumerable<SystemObject> objects)
    {
        var index = new Dictionary<string, SystemObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in objects)
        {
            index.TryAdd($"{item.Kind}:{item.Name}", item);
        }

        return index;
    }
}

public enum SystemChangeKind
{
    Added,
    Changed,
    Removed,
}

/// <summary>Изменение системного объекта за сессию.</summary>
public sealed record SystemChange(SystemObject Item, SystemChangeKind Kind, string? Before, string? After);
