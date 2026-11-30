using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Core.Correlation;

/// <summary>Итог изменения файла за сессию.</summary>
public enum FileChangeKind
{
    /// <summary>Создан процессом сессии и остался.</summary>
    Created,

    /// <summary>Записан через временный файл, созданный в сессии, и переименование (атомарное сохранение).</summary>
    Written,

    /// <summary>Существовал до сессии (или создан не ею) и изменён.</summary>
    Modified,

    /// <summary>Существовал до сессии и удалён.</summary>
    Deleted,

    /// <summary>Существовал до сессии и переименован (перемещён).</summary>
    Renamed,

    /// <summary>Создан в сессии и в ней же удалён или переименован в другой файл.</summary>
    Temporary,
}

/// <summary>Изменение файла или папки за сессию с классом достоверности (COR-01).</summary>
/// <param name="Basis">Основание класса — текстом для отчёта.</param>
/// <param name="Counterpart">Для переименования — новый путь (у <see cref="FileChangeKind.Renamed"/>, <see cref="FileChangeKind.Temporary"/>) или прежний (у <see cref="FileChangeKind.Written"/>).</param>
public sealed record FileChange(
    string Path,
    ChangeZone Zone,
    FileChangeKind Kind,
    Confidence Confidence,
    string Basis,
    IReadOnlyList<ProcessKey> Processes,
    DateTime FirstUtc,
    DateTime LastUtc,
    int Events,
    bool IsDirectory,
    string? Counterpart = null);

/// <summary>Итог изменения ключа или значения реестра за сессию.</summary>
public enum RegistryChangeKind
{
    KeyCreated,
    KeyDeleted,
    ValueSet,
    ValueDeleted,
}

/// <summary>Изменение реестра за сессию (ключ или значение).</summary>
public sealed record RegistryChange(
    string KeyPath,
    string? ValueName,
    ChangeZone Zone,
    RegistryChangeKind Kind,
    Confidence Confidence,
    string Basis,
    IReadOnlyList<ProcessKey> Processes,
    DateTime FirstUtc,
    DateTime LastUtc,
    int Events);

/// <summary>Событие файла сессии для корреляции (из базы).</summary>
public sealed record ObservedFileEvent(DateTime TimeUtc, ProcessKey Process, FileOperation Operation, string Path, string? NewPath, bool IsDirectory);

/// <summary>Событие реестра сессии для корреляции (из базы).</summary>
public sealed record ObservedRegistryEvent(DateTime TimeUtc, ProcessKey Process, RegistryOperation Operation, string KeyPath, string? ValueName);

/// <summary>
/// Корреляция изменений сессии (COR-01…03, AGT-07). Все события — от процессов сессии
/// (корень и потомки, AGT-01), поэтому вопрос не «чей объект», а «создан ли он сессией».
/// </summary>
/// <remarks>
/// <para>Формальные правила (COR-07), события пути — по времени:</para>
/// <list type="number">
/// <item>Создание (Create) пути → путь «создан в сессии».</item>
/// <item>Запись в путь, созданный в сессии, его не меняет; запись в другой путь → «изменён».</item>
/// <item>Удаление пути, созданного в сессии → «временный»; другого → «удалён».</item>
/// <item>Переименование A → B: если A создан в сессии, B получает «записан» (атомарное сохранение:
/// содержимое B создано сессией), A — «временный». Иначе B — «переименован из A», A — «перемещён в B».
/// Если новое имя неизвестно, A — «переименован» без цели.</item>
/// <item>Класс: «создан», «записан», «временный» → <b>подтверждено</b> (объект создан процессом
/// сессии во время наблюдения, COR-02); «изменён», «удалён», «переименован» → <b>наблюдалось</b>
/// (объект изменён процессом сессии, но создан до неё или не ею, COR-03).</item>
/// </list>
/// <para>Реестр: создание ключа → подтверждено; изменения значений и удаления в ключе, не
/// созданном в сессии, → наблюдалось; в созданном → подтверждено.</para>
/// </remarks>
public static class ChangeCorrelator
{
    public const string BasisCreated = "создан процессом сессии во время наблюдения";
    public const string BasisWritten = "записан процессом сессии через временный файл и переименование";
    public const string BasisModified = "изменён процессом сессии; создан до сессии или не ею";
    public const string BasisRenamed = "переименован процессом сессии; создан до сессии или не ею";
    public const string BasisDeleted = "удалён процессом сессии; создан до сессии или не ею";

    public static IReadOnlyList<FileChange> Files(IEnumerable<ObservedFileEvent> events, ChangeZones zones)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(zones);
        var states = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);

        State Get(string path, ObservedFileEvent e)
        {
            if (!states.TryGetValue(path, out var state))
            {
                states[path] = state = new State(path, e.TimeUtc, e.IsDirectory);
            }

            state.Touch(e);
            return state;
        }

        foreach (var e in events.OrderBy(e => e.TimeUtc))
        {
            switch (e.Operation)
            {
                case FileOperation.Create:
                    var created = Get(e.Path, e);
                    created.Kind = FileChangeKind.Created;
                    created.CreatedInSession = true;
                    break;

                case FileOperation.Write:
                    var written = Get(e.Path, e);
                    if (!written.CreatedInSession)
                    {
                        written.Kind = FileChangeKind.Modified;
                    }

                    break;

                case FileOperation.Delete:
                    var deleted = Get(e.Path, e);
                    deleted.Kind = deleted.CreatedInSession ? FileChangeKind.Temporary : FileChangeKind.Deleted;
                    break;

                case FileOperation.Rename:
                    var source = Get(e.Path, e);
                    if (e.NewPath is not { Length: > 0 } newPath)
                    {
                        if (!source.CreatedInSession)
                        {
                            source.Kind = FileChangeKind.Renamed;
                        }

                        break;
                    }

                    var target = Get(newPath, e);
                    target.Counterpart = e.Path;
                    source.Counterpart = newPath;
                    if (source.CreatedInSession)
                    {
                        target.Kind = FileChangeKind.Written;
                        target.CreatedInSession = true;
                        source.Kind = FileChangeKind.Temporary;
                    }
                    else
                    {
                        target.Kind = FileChangeKind.Renamed;
                        source.Kind = FileChangeKind.Renamed;
                    }

                    break;
            }
        }

        return [.. states.Values
            .Where(s => s.Kind is not null)
            .Select(s =>
            {
                var kind = s.Kind!.Value;
                var (confidence, basis) = kind switch
                {
                    FileChangeKind.Created or FileChangeKind.Temporary => (Confidence.Confirmed, BasisCreated),
                    FileChangeKind.Written => (Confidence.Confirmed, BasisWritten),
                    FileChangeKind.Modified => (Confidence.Observed, BasisModified),
                    FileChangeKind.Deleted => (Confidence.Observed, BasisDeleted),
                    _ => (Confidence.Observed, BasisRenamed),
                };
                return new FileChange(s.Path, zones.OfFile(s.Path), kind, confidence, basis, s.Processes, s.FirstUtc, s.LastUtc, s.Events, s.IsDirectory, s.Counterpart);
            })
            .OrderBy(c => c.Zone)
            .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)];
    }

    public static IReadOnlyList<RegistryChange> Registry(IEnumerable<ObservedRegistryEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var createdKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changes = new Dictionary<(string Key, string? Value), RegistryState>();
        foreach (var e in events.OrderBy(e => e.TimeUtc))
        {
            if (e.Operation == RegistryOperation.CreateKey)
            {
                createdKeys.Add(e.KeyPath);
            }

            var value = e.Operation is RegistryOperation.SetValue or RegistryOperation.DeleteValue ? e.ValueName ?? string.Empty : null;
            if (!changes.TryGetValue((e.KeyPath, value), out var state))
            {
                changes[(e.KeyPath, value)] = state = new RegistryState(e.TimeUtc);
            }

            state.Last = e.TimeUtc;
            state.Events++;
            state.Kind = e.Operation switch
            {
                RegistryOperation.CreateKey => RegistryChangeKind.KeyCreated,
                RegistryOperation.DeleteKey => RegistryChangeKind.KeyDeleted,
                RegistryOperation.SetValue => RegistryChangeKind.ValueSet,
                _ => RegistryChangeKind.ValueDeleted,
            };
            if (!state.Processes.Contains(e.Process))
            {
                state.Processes.Add(e.Process);
            }
        }

        return [.. changes
            .Select(c =>
            {
                var inCreatedKey = createdKeys.Contains(c.Key.Key);
                var confirmed = c.Value.Kind == RegistryChangeKind.KeyCreated || inCreatedKey;
                return new RegistryChange(
                    c.Key.Key,
                    c.Key.Value,
                    ChangeZones.OfRegistry(c.Key.Key),
                    c.Value.Kind,
                    confirmed ? Confidence.Confirmed : Confidence.Observed,
                    confirmed ? "ключ создан процессом сессии во время наблюдения" : "изменено процессом сессии; ключ создан до сессии или не ею",
                    c.Value.Processes,
                    c.Value.First,
                    c.Value.Last,
                    c.Value.Events);
            })
            .OrderBy(c => c.Zone)
            .ThenBy(c => c.KeyPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.ValueName, StringComparer.OrdinalIgnoreCase)];
    }

    private sealed class State(string path, DateTime first, bool isDirectory)
    {
        public string Path { get; } = path;

        public bool IsDirectory { get; private set; } = isDirectory;

        public FileChangeKind? Kind { get; set; }

        public bool CreatedInSession { get; set; }

        public string? Counterpart { get; set; }

        public DateTime FirstUtc { get; } = first;

        public DateTime LastUtc { get; private set; } = first;

        public int Events { get; private set; }

        public List<ProcessKey> Processes { get; } = [];

        public void Touch(ObservedFileEvent e)
        {
            Events++;
            LastUtc = e.TimeUtc;
            IsDirectory |= e.IsDirectory;
            if (!Processes.Contains(e.Process))
            {
                Processes.Add(e.Process);
            }
        }
    }

    private sealed class RegistryState(DateTime first)
    {
        public DateTime First { get; } = first;

        public DateTime Last { get; set; } = first;

        public int Events { get; set; }

        public RegistryChangeKind Kind { get; set; }

        public List<ProcessKey> Processes { get; } = [];
    }
}
