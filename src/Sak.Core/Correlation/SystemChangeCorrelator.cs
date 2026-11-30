using Sak.Core.Processes;
using Sak.Core.SystemState;

namespace Sak.Core.Correlation;

/// <summary>Системное изменение сессии с классом достоверности (SYS-02, SYS-04, COR-01).</summary>
public sealed record ReportSystemChange(
    SystemObjectKind Kind,
    string Name,
    SystemChangeKind Change,
    string? Before,
    string? After,
    Confidence Confidence,
    string Basis,
    IReadOnlyList<ProcessKey> Processes,
    DateTime? TouchedUtc = null);

/// <summary>
/// Привязка разницы снимков «до и после» к событиям сессии.
/// </summary>
/// <remarks>
/// <para>Формальные правила (COR-07):</para>
/// <list type="number">
/// <item>Объект в реестре затронут сессией, если процесс сессии изменял его значение (или любое
/// значение ключа, если объект — весь ключ; для службы — что угодно внутри её ключа).
/// Объект-файл затронут, если процесс сессии менял этот файл или что-то внутри папки.</item>
/// <item>Затронут и добавлен → <b>подтверждено</b> (создан процессом сессии). Затронут и изменён
/// или удалён → <b>наблюдалось</b>.</item>
/// <item>Не затронут ни одним событием сессии → <b>предполагается</b>: изменилось за время
/// сессии, но могло быть сделано другим приложением (сессии и фоновые программы идут параллельно).</item>
/// <item>Ключ, открытый до начала наблюдения, ETW называет только адресом (<c>&lt;ключ 0x…&gt;</c>, D-007).
/// Если имя значения такого события совпадает с именем значения ровно одного изменённого
/// объекта снимка, событие относится к этому объекту (<see cref="ResolveUnnamedKeys"/>).</item>
/// <item>Файл объекта внутри шумной папки, в которую писала сессия (сводка FS-04), — затронут:
/// отдельных событий таких файлов нет, есть сводка.</item>
/// </list>
/// </remarks>
public static class SystemChangeCorrelator
{
    public static IReadOnlyList<ReportSystemChange> Attribute(
        IEnumerable<SystemChange> changes,
        IReadOnlyList<ObservedFileEvent> files,
        IReadOnlyList<ObservedRegistryEvent> registry,
        IReadOnlyList<(string Folder, ProcessKey Process, DateTime FirstUtc)>? noisy = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        noisy ??= [];
        return [.. changes.Select(change =>
        {
            var item = change.Item;
            var processes = new List<ProcessKey>();
            DateTime? touched = null;
            void Touch(ProcessKey process, DateTime time)
            {
                if (!processes.Contains(process))
                {
                    processes.Add(process);
                }

                touched = touched is { } t && t <= time ? t : time;
            }

            if (item.RegistryKey is { } key)
            {
                var whole = item.RegistryValue is null;
                foreach (var e in registry)
                {
                    var hit = item.Kind == SystemObjectKind.Service
                        ? e.KeyPath.Equals(key, StringComparison.OrdinalIgnoreCase) || e.KeyPath.StartsWith(key + '\\', StringComparison.OrdinalIgnoreCase)
                        : e.KeyPath.Equals(key, StringComparison.OrdinalIgnoreCase)
                            && (whole || string.Equals(e.ValueName ?? string.Empty, item.RegistryValue, StringComparison.OrdinalIgnoreCase));
                    if (hit)
                    {
                        Touch(e.Process, e.TimeUtc);
                    }
                }
            }

            if (item.FilePath is { } path)
            {
                var folder = ChangeZones.WithSeparator(path);
                foreach (var e in files)
                {
                    var hit = e.Path.Equals(path, StringComparison.OrdinalIgnoreCase)
                        || e.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                        || (e.NewPath is { } np && (np.Equals(path, StringComparison.OrdinalIgnoreCase) || np.StartsWith(folder, StringComparison.OrdinalIgnoreCase)));
                    if (hit)
                    {
                        Touch(e.Process, e.TimeUtc);
                    }
                }

                foreach (var (noisyFolder, process, first) in noisy)
                {
                    if (ChangeZones.IsUnder(path, ChangeZones.WithSeparator(noisyFolder)))
                    {
                        Touch(process, first);
                    }
                }
            }

            var (confidence, basis) = processes.Count == 0
                ? (Confidence.Assumed, "изменилось за время сессии; событие процесса сессии не найдено — могло сделать другое приложение")
                : change.Kind == SystemChangeKind.Added
                    ? (Confidence.Confirmed, "создано процессом сессии во время наблюдения")
                    : (Confidence.Observed, change.Kind == SystemChangeKind.Removed ? "удалено процессом сессии" : "изменено процессом сессии");
            return new ReportSystemChange(item.Kind, item.Name, change.Kind, change.Before, change.After, confidence, basis, processes, touched);
        })];
    }

    /// <summary>Признак ключа без имени в событии реестра (D-007).</summary>
    public static bool IsUnnamedKey(string keyPath) => keyPath.StartsWith("<ключ 0x", StringComparison.Ordinal);

    /// <summary>
    /// Подставляет имя ключа из снимка в события безымянных ключей: по имени значения, если оно
    /// совпадает ровно с одним изменённым объектом снимка в реестре.
    /// </summary>
    public static IReadOnlyList<ObservedRegistryEvent> ResolveUnnamedKeys(IReadOnlyList<ObservedRegistryEvent> registry, IEnumerable<SystemChange> changes)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var byValue = changes
            .Where(c => c.Item.RegistryKey is not null && c.Item.RegistryValue is { Length: > 0 })
            .GroupBy(c => c.Item.RegistryValue!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Item.RegistryKey!, StringComparer.OrdinalIgnoreCase);
        return [.. registry.Select(e =>
            IsUnnamedKey(e.KeyPath) && e.ValueName is { Length: > 0 } value && byValue.TryGetValue(value, out var key)
                ? e with { KeyPath = key }
                : e)];
    }
}
