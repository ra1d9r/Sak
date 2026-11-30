using System.Diagnostics;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>
/// Отчёт замера <c>sak probe --report</c>: нагрузка Sak, поток событий, потери ETW, доля
/// процесса System и объём изменённых файлов. По этим данным уточняются пороги п. 4.5 ТЗ
/// и выбирается механизм снимков (AGT-08).
/// </summary>
/// <remarks>
/// <see cref="Observe"/> вызывается из потока сборщика, <see cref="Sample"/> — из основного;
/// у них разные данные. <see cref="Write"/> — после остановки сборщика.
/// </remarks>
internal sealed class ProbeReport : IDisposable
{
    internal const int SystemPid = 4;
    private const int TopCount = 10;

    private readonly string _workDir;
    private readonly string _profileDir;
    private readonly EventCounters _counters;
    private readonly Func<long> _eventsLost;
    private readonly Process _self = Process.GetCurrentProcess();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<LoadSample> _samples = [];
    private LoadSample _previous;

    private readonly Dictionary<string, long> _byProcess = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _byProcessInScope = new(StringComparer.OrdinalIgnoreCase);
    private readonly long[] _systemCounts = new long[EventCounters.KindCount];
    private readonly long[] _scopeCounts = new long[EventCounters.KindCount];
    private readonly Dictionary<string, FileChange> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _registryKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, long> _unnamedWrites = [];
    private long _directoryEvents;

    /// <param name="workDir">Рабочая папка запуска: зона «в проекте».</param>
    public ProbeReport(EventCounters counters, Func<long> eventsLost, string workDir)
    {
        _counters = counters;
        _eventsLost = eventsLost;
        _workDir = WithSeparator(Path.GetFullPath(workDir));
        _profileDir = WithSeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _previous = Take();
    }

    [Flags]
    internal enum FileChange
    {
        None = 0,

        /// <summary>Первая операция за наблюдение — создание: файла до начала не было.</summary>
        CreatedFirst = 1,
        Created = 2,
        Written = 4,
        Deleted = 8,
        RenamedFrom = 16,
        RenamedTo = 32,
    }

    internal IReadOnlyDictionary<string, FileChange> Files => _files;

    /// <summary>
    /// Учитывает событие. <paramref name="inScope"/> — событие попало в вывод
    /// (дерево <c>--run</c> или <c>--attach</c>).
    /// </summary>
    public void Observe(SystemEvent systemEvent, ProcessTreeNode? node, bool inScope)
    {
        if (EventCounters.KindOf(systemEvent) is not { } kind)
        {
            return;
        }

        var name = node?.Instance.ImageName is { Length: > 0 } image ? image : "?";
        Increment(_byProcess, name);
        if (systemEvent.Process.Pid == SystemPid)
        {
            _systemCounts[(int)kind]++;
        }

        if (!inScope)
        {
            return;
        }

        _scopeCounts[(int)kind]++;
        Increment(_byProcessInScope, name);
        switch (systemEvent)
        {
            case FileEvent { IsDirectory: true }:
                _directoryEvents++;
                break;
            case FileEvent { Operation: FileOperation.Create } file:
                Mark(file.Path, FileChange.Created);
                break;
            case FileEvent { Operation: FileOperation.Write } file:
                Mark(file.Path, FileChange.Written);
                break;
            case FileEvent { Operation: FileOperation.Delete } file:
                Mark(file.Path, FileChange.Deleted);
                break;
            case FileEvent { Operation: FileOperation.Rename } file:
                Mark(file.Path, FileChange.RenamedFrom);
                if (file.NewPath is { Length: > 0 } newPath)
                {
                    Mark(newPath, FileChange.RenamedTo);
                }

                break;
            case RegistryEvent registry:
                _registryKeys.Add(registry.Container is null ? registry.KeyPath : $"{registry.Container}:{registry.KeyPath}");
                break;
        }
    }

    /// <summary>Запись в файл без имени (D-007) процессом <paramref name="pid"/>.</summary>
    public void ObserveUnnamedWrite(int pid) => _unnamedWrites[pid] = _unnamedWrites.GetValueOrDefault(pid) + 1;

    /// <summary>Замер нагрузки; вызывается раз в секунду.</summary>
    public void Sample()
    {
        var current = Take();
        _samples.Add(current with
        {
            CpuPercent = Percent(_previous, current),
            EventsPerSecond = (current.Events - _previous.Events) / Math.Max((current.Elapsed - _previous.Elapsed).TotalSeconds, 0.001),
        });
        _previous = current;
    }

    /// <param name="view">Дерево и область наблюдения: по ним записи без имени относятся к процессам.</param>
    public void Write(string path, ReportContext context, ProbeView view)
    {
        var final = Take();
        var cpuAvg = context.Elapsed.TotalMilliseconds <= 0
            ? 0
            : (final.Cpu - context.CpuBefore).TotalMilliseconds / context.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
        var total = Enumerable.Range(0, EventCounters.KindCount).Sum(k => _counters.Get((EventKind)k));
        var lost = _eventsLost();
        var fileTotal = Sum(_counters, EventKind.FileCreate, EventKind.FileDelete);
        var systemFiles = SumArray(_systemCounts, EventKind.FileCreate, EventKind.FileDelete);
        var systemWrites = _systemCounts[(int)EventKind.FileWrite];
        var writes = _counters.Get(EventKind.FileWrite);

        using var stream = File.Create(path);
        using var json = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });

        json.WriteStartObject();
        json.WriteString("label", context.Label);
        json.WriteString("startedUtc", context.StartedUtc.ToString("O", CultureInfo.InvariantCulture));
        json.WriteNumber("seconds", Math.Round(final.Elapsed.TotalSeconds, 1));
        json.WriteString("run", context.Run);
        json.WriteString("workDir", _workDir);
        json.WriteBoolean("files", context.Files);
        json.WriteBoolean("registry", context.Registry);
        json.WriteBoolean("redirectedOutput", Console.IsOutputRedirected);
        json.WriteNumber("exitCode", context.ExitCode is { } code ? code : -1);

        json.WriteStartObject("machine");
        json.WriteString("os", Environment.OSVersion.VersionString);
        json.WriteNumber("processors", Environment.ProcessorCount);
        json.WriteNumber("memoryMb", GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024 / 1024);
        json.WriteEndObject();

        json.WriteStartObject("sak");
        json.WriteNumber("cpuAvgPercent", Math.Round(cpuAvg, 3));
        WriteDistribution(json, "cpuPercent", _samples.Select(s => s.CpuPercent));
        WriteDistribution(json, "workingSetMb", _samples.Select(s => s.WorkingSet / 1048576.0));
        WriteDistribution(json, "privateMb", _samples.Select(s => s.PrivateBytes / 1048576.0));
        json.WriteNumber("peakWorkingSetMb", Math.Round(_self.PeakWorkingSet64 / 1048576.0, 1));
        json.WriteEndObject();

        json.WriteStartObject("events");
        json.WriteNumber("total", total);
        json.WriteNumber("inScope", _counters.ShownTotal);
        WriteDistribution(json, "perSecond", _samples.Select(s => s.EventsPerSecond));
        WriteKinds(json, "byKind", k => _counters.Get(k));
        WriteKinds(json, "inScopeByKind", k => _scopeCounts[(int)k]);
        json.WriteNumber("lost", lost);
        json.WriteNumber("lostPercent", Math.Round(Share(lost, total + lost), 4));
        json.WriteEndObject();

        json.WriteStartObject("system");
        WriteKinds(json, "byKind", k => _systemCounts[(int)k]);
        json.WriteNumber("fileEventsPercent", Math.Round(Share(systemFiles, fileTotal), 2));
        json.WriteNumber("fileWritesPercent", Math.Round(Share(systemWrites, writes), 2));
        json.WriteNumber("allEventsPercent", Math.Round(Share(_systemCounts.Sum(), total), 2));
        json.WriteEndObject();

        WriteUnnamed(json, view);
        WriteTop(json, "topProcesses", _byProcess);
        WriteTop(json, "topProcessesInScope", _byProcessInScope);
        WriteFiles(json);

        json.WriteStartObject("registryInScope");
        json.WriteNumber("keys", _registryKeys.Count);
        json.WriteNumber("hkcu", _registryKeys.Count(k => k.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)));
        json.WriteNumber("hklm", _registryKeys.Count(k => k.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase)));
        json.WriteEndObject();

        json.WriteEndObject();
    }

    public void Dispose() => _self.Dispose();

    /// <summary>Зона файла: в рабочей папке, в профиле пользователя или в системе.</summary>
    internal static string ZoneOf(string path, string workDir, string profileDir) =>
        path.StartsWith(workDir, StringComparison.OrdinalIgnoreCase) ? "project"
        : path.StartsWith(profileDir, StringComparison.OrdinalIgnoreCase) ? "profile"
        : "system";

    /// <summary>Файл был до начала наблюдения и изменён — снимку нужна его копия.</summary>
    internal static bool NeedsCopy(FileChange change) =>
        !change.HasFlag(FileChange.CreatedFirst)
        && (change & (FileChange.Written | FileChange.Deleted | FileChange.RenamedFrom)) != 0;

    internal static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0)
        {
            return 0;
        }

        var index = (int)Math.Ceiling(p / 100 * sorted.Count) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }

    private void Mark(string path, FileChange change)
    {
        if (path.Length == 0)
        {
            return;
        }

        if (!_files.TryGetValue(path, out var existing))
        {
            existing = change is FileChange.Created or FileChange.RenamedTo ? FileChange.CreatedFirst : FileChange.None;
        }

        _files[path] = existing | change;
    }

    private void WriteFiles(Utf8JsonWriter json)
    {
        var copies = _files.Where(f => NeedsCopy(f.Value)).Select(f => f.Key).ToList();
        var created = _files.Where(f => f.Value.HasFlag(FileChange.CreatedFirst)).ToList();
        long copyBytes = 0;
        long largest = 0;
        var copiesExisting = 0;
        foreach (var path in copies)
        {
            var size = SizeOf(path);
            if (size is { } bytes)
            {
                copiesExisting++;
                copyBytes += bytes;
                largest = Math.Max(largest, bytes);
            }
        }

        json.WriteStartObject("filesInScope");
        json.WriteNumber("distinct", _files.Count);
        json.WriteNumber("directoryEvents", _directoryEvents);
        json.WriteNumber("created", created.Count);
        json.WriteNumber("createdThenDeleted", created.Count(f => f.Value.HasFlag(FileChange.Deleted) || f.Value.HasFlag(FileChange.RenamedFrom)));
        json.WriteNumber("preexistingChanged", copies.Count);
        json.WriteNumber("preexistingStillPresent", copiesExisting);
        json.WriteNumber("preexistingSizeMb", Math.Round(copyBytes / 1048576.0, 2));
        json.WriteNumber("preexistingLargestMb", Math.Round(largest / 1048576.0, 2));
        json.WriteNumber("createdSizeMb", Math.Round(created.Sum(f => SizeOf(f.Key) ?? 0) / 1048576.0, 2));

        json.WriteStartObject("byZone");
        foreach (var zone in new[] { "project", "profile", "system" })
        {
            json.WriteStartObject(zone);
            json.WriteNumber("created", created.Count(f => ZoneOf(f.Key, _workDir, _profileDir) == zone));
            json.WriteNumber("preexistingChanged", copies.Count(p => ZoneOf(p, _workDir, _profileDir) == zone));
            json.WriteEndObject();
        }

        json.WriteEndObject();

        // Папки, где менялись существовавшие файлы, — кандидаты в зоны снимка.
        var folders = copies
            .GroupBy(p => Path.GetDirectoryName(p) ?? p, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (long)g.Count(), StringComparer.OrdinalIgnoreCase);
        WriteTop(json, "preexistingTopFolders", folders);
        json.WriteEndObject();
    }

    /// <summary>
    /// Записи без имени файла по процессам. PID сопоставляется с последним экземпляром в дереве:
    /// за время замера PID почти никогда не выдаётся повторно.
    /// </summary>
    private void WriteUnnamed(Utf8JsonWriter json, ProbeView view)
    {
        var latest = view.Tree.Nodes
            .GroupBy(n => n.Instance.Pid)
            .ToDictionary(g => g.Key, g => g.MaxBy(n => n.Instance.CreatedUtc)!);
        var byName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long inScope = 0;
        foreach (var (pid, count) in _unnamedWrites)
        {
            var node = latest.GetValueOrDefault(pid);
            var name = node?.Instance.ImageName is { Length: > 0 } image
                ? image
                : string.Create(CultureInfo.InvariantCulture, $"PID {pid}");
            byName[name] = byName.GetValueOrDefault(name) + count;
            if (node is not null && view.IsShown(node))
            {
                inScope += count;
            }
        }

        json.WriteStartObject("unnamedFileWrites");
        json.WriteNumber("total", _unnamedWrites.Values.Sum());
        json.WriteNumber("inScope", view.IsRunMode ? inScope : _unnamedWrites.Values.Sum());
        WriteTop(json, "byProcess", byName);
        json.WriteEndObject();
    }

    private static long? SizeOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private LoadSample Take()
    {
        _self.Refresh();
        var events = Enumerable.Range(0, EventCounters.KindCount).Sum(k => _counters.Get((EventKind)k));
        return new LoadSample(_clock.Elapsed, _self.TotalProcessorTime, _self.WorkingSet64, _self.PrivateMemorySize64, events, 0, 0);
    }

    private static double Percent(LoadSample previous, LoadSample current)
    {
        var wall = (current.Elapsed - previous.Elapsed).TotalMilliseconds;
        return wall <= 0 ? 0 : (current.Cpu - previous.Cpu).TotalMilliseconds / wall / Environment.ProcessorCount * 100;
    }

    private static void WriteDistribution(Utf8JsonWriter json, string name, IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        json.WriteStartObject(name);
        json.WriteNumber("avg", Math.Round(sorted.Count == 0 ? 0 : sorted.Average(), 3));
        json.WriteNumber("p95", Math.Round(Percentile(sorted, 95), 3));
        json.WriteNumber("max", Math.Round(sorted.Count == 0 ? 0 : sorted[^1], 3));
        json.WriteEndObject();
    }

    private static void WriteKinds(Utf8JsonWriter json, string name, Func<EventKind, long> count)
    {
        json.WriteStartObject(name);
        foreach (var kind in Enum.GetValues<EventKind>())
        {
            json.WriteNumber(JsonNamingPolicy.CamelCase.ConvertName(kind.ToString()), count(kind));
        }

        json.WriteEndObject();
    }

    private static void WriteTop(Utf8JsonWriter json, string name, Dictionary<string, long> counts)
    {
        json.WriteStartObject(name);
        foreach (var (key, value) in counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(TopCount))
        {
            json.WriteNumber(key, value);
        }

        json.WriteEndObject();
    }

    private static void Increment(Dictionary<string, long> counts, string key) =>
        counts[key] = counts.GetValueOrDefault(key) + 1;

    private static long Sum(EventCounters counters, EventKind first, EventKind last)
    {
        long sum = 0;
        for (var k = (int)first; k <= (int)last; k++)
        {
            sum += counters.Get((EventKind)k);
        }

        return sum;
    }

    private static long SumArray(long[] counts, EventKind first, EventKind last)
    {
        long sum = 0;
        for (var k = (int)first; k <= (int)last; k++)
        {
            sum += counts[k];
        }

        return sum;
    }

    private static double Share(long part, long whole) => whole == 0 ? 0 : (double)part / whole * 100;

    private static string WithSeparator(string path) =>
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    private readonly record struct LoadSample(
        TimeSpan Elapsed,
        TimeSpan Cpu,
        long WorkingSet,
        long PrivateBytes,
        long Events,
        double CpuPercent,
        double EventsPerSecond);
}

/// <summary>Сведения о запуске для отчёта замера.</summary>
internal sealed record ReportContext(
    string? Label,
    DateTime StartedUtc,
    string? Run,
    bool Files,
    bool Registry,
    int? ExitCode,
    TimeSpan Elapsed,
    TimeSpan CpuBefore);
