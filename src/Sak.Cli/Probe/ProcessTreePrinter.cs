using System.Globalization;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>Печатает дерево процессов, запущенных за время наблюдения (итог <c>sak probe</c>).</summary>
internal static class ProcessTreePrinter
{
    public static void Print(ProbeView view, TextWriter output)
    {
        var tops = view.TreeTops().ToList();
        output.WriteLine();
        if (tops.Count == 0)
        {
            output.WriteLine("Дерево процессов: за время наблюдения процессы не запускались.");
            return;
        }

        output.WriteLine("Дерево процессов, запущенных за время наблюдения:");
        foreach (var top in tops)
        {
            foreach (var (node, depth) in ProcessTree.Walk(top))
            {
                var parent = depth == 0 ? $"  ← {ProcessNames.ParentOf(node)}" : string.Empty;
                output.WriteLine($"  {new string(' ', depth * 2)}{ProcessNames.Describe(node.Instance)}{parent}  {State(node.Instance)}");
            }
        }
    }

    private static string State(ProcessInstance instance) => instance.HasExited
        ? string.Create(CultureInfo.InvariantCulture, $"(код {instance.ExitCode})")
        : "(работает)";
}
