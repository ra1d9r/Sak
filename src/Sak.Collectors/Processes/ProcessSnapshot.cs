using Sak.Collectors.Native;
using Sak.Collectors.Paths;
using Sak.Core.Processes;

namespace Sak.Collectors.Processes;

/// <summary>Процесс, как его видит снимок.</summary>
/// <param name="ExeName">Имя исполняемого файла из Toolhelp32 (всегда есть).</param>
/// <param name="CreatedUtc">Время создания; <c>null</c>, если процесс недоступен без прав администратора.</param>
/// <param name="ImagePath">Полный путь; <c>null</c>, если недоступен.</param>
public sealed record RawProcess(int Pid, int ParentPid, string ExeName, DateTime? CreatedUtc, string? ImagePath);

/// <summary>Снимок работающих процессов и их дерево (PRC-01, PRC-05).</summary>
/// <param name="Processes">Экземпляры процессов.</param>
/// <param name="WithoutDetails">Процессы, время создания и путь которых недоступны без прав администратора.</param>
/// <param name="UnverifiedLinks">
/// Процессы, связь которых с родителем взята только по PID родителя: время создания одного из двух
/// недоступно, и проверить, что PID не занят заново другим процессом, нельзя.
/// </param>
public sealed record ProcessSnapshotResult(
    IReadOnlyList<ProcessInstance> Processes,
    ProcessTree Tree,
    DateTime TakenUtc,
    int WithoutDetails,
    IReadOnlySet<ProcessKey> UnverifiedLinks);

/// <summary>
/// Снимок процессов без прав администратора: Toolhelp32 (PID, родитель, имя) и
/// <c>PROCESS_QUERY_LIMITED_INFORMATION</c> (время создания, путь).
/// </summary>
/// <remarks>
/// Связь с родителем проверяется так же, как по событиям ETW (PRC-03): родитель признаётся,
/// только если создан не позже потомка, иначе его PID уже занят другим процессом.
/// Если время одного из двух недоступно (системные службы без прав администратора), связь берётся
/// по PID родителя и помечается как непроверенная — как это делают диспетчеры процессов.
/// </remarks>
public static class ProcessSnapshot
{
    /// <summary>Время создания для процессов, у которых оно недоступно.</summary>
    public static readonly DateTime UnknownCreation = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);

    public static ProcessSnapshotResult Take(TimeProvider? time = null)
    {
        var takenUtc = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var normalizer = FilePathNormalizer.ForCurrentSystem();
        var raw = new List<RawProcess>();
        foreach (var (pid, parentPid, exeName) in ToolHelp.Processes())
        {
            if (pid == 0)
            {
                // Процесс бездействия системы — не процесс в обычном смысле.
                continue;
            }

            DateTime? created = null;
            string? path = null;
            if (ProcessInfo.TryQuery(pid, out var createdUtc, out var imagePath))
            {
                created = createdUtc;
                path = imagePath is not null && normalizer.TryNormalize(imagePath, out var normalized) ? normalized : imagePath;
            }

            raw.Add(new RawProcess(pid, parentPid, exeName, created, path));
        }

        return Build(raw, takenUtc);
    }

    /// <summary>Строит экземпляры и дерево по сырым данным снимка.</summary>
    public static ProcessSnapshotResult Build(IEnumerable<RawProcess> processes, DateTime takenUtc)
    {
        ArgumentNullException.ThrowIfNull(processes);

        var byPid = new Dictionary<int, RawProcess>();
        foreach (var process in processes)
        {
            byPid[process.Pid] = process;
        }

        var tree = new ProcessTree();
        var instances = new List<ProcessInstance>();
        var unverified = new HashSet<ProcessKey>();
        foreach (var process in byPid.Values.OrderBy(p => p.CreatedUtc ?? UnknownCreation).ThenBy(p => p.Pid))
        {
            var key = new ProcessKey(process.Pid, process.CreatedUtc ?? UnknownCreation);
            var hasParent = process.ParentPid > 0 && process.ParentPid != process.Pid;
            ProcessKey? parentKey = null;
            if (hasParent && byPid.TryGetValue(process.ParentPid, out var parent))
            {
                if (process.CreatedUtc is { } childCreated && parent.CreatedUtc is { } parentCreated)
                {
                    parentKey = parentCreated <= childCreated ? new ProcessKey(parent.Pid, parentCreated) : null;
                }
                else
                {
                    parentKey = new ProcessKey(parent.Pid, parent.CreatedUtc ?? UnknownCreation);
                    unverified.Add(key);
                }
            }

            var instance = new ProcessInstance(key, parentKey, process.ImagePath ?? process.ExeName, CommandLine: null)
            {
                ParentPid = hasParent ? process.ParentPid : null,
            };
            instances.Add(instance);
            tree.Add(instance, alreadyRunning: true);
        }

        var withoutDetails = byPid.Values.Count(p => p.CreatedUtc is null);
        return new ProcessSnapshotResult(instances, tree, takenUtc, withoutDetails, unverified);
    }
}
