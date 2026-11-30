using System.Globalization;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>Подписи процессов в выводе <c>sak probe</c>.</summary>
internal static class ProcessNames
{
    /// <summary><c>notepad.exe [1234]</c>.</summary>
    public static string Describe(ProcessInstance instance) =>
        string.Create(CultureInfo.InvariantCulture, $"{instance.ImageName ?? "?"} [{instance.Pid}]");

    /// <summary>Подпись родителя: имя, если родитель в дереве, иначе пометка, что он неизвестен.</summary>
    public static string ParentOf(ProcessTreeNode? node)
    {
        if (node?.Parent is { } parent)
        {
            return Describe(parent.Instance);
        }

        if (node?.Instance.ParentKey is { } parentKey)
        {
            // Родитель известен системе, но не попал в дерево: процессы Sak не показываются.
            return parentKey.Pid == Environment.ProcessId
                ? string.Create(CultureInfo.InvariantCulture, $"Sak [{parentKey.Pid}]")
                : string.Create(CultureInfo.InvariantCulture, $"PID {parentKey.Pid}");
        }

        return node?.Instance.ParentPid is { } pid
            ? string.Create(CultureInfo.InvariantCulture, $"родитель неизвестен (был PID {pid})")
            : "родитель неизвестен";
    }
}
