using System.Globalization;
using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>
/// Выводит события в консоль построчно, с отступом по дереву процессов. Вызывается из потока сборщика.
/// </summary>
internal sealed class ConsoleEventSink(ProcessTree tree) : IProbeOutput
{
    private const int KindWidth = 7;
    private const int TimeWidth = 14;
    private const int MaxIndentLevels = 16;

    public void Write(SystemEvent systemEvent, ProcessTreeNode? node, int depth)
    {
        switch (systemEvent)
        {
            case ProcessStartedEvent started:
                var line = $"{ProcessNames.Describe(started.Instance)}  ← {ProcessNames.ParentOf(node)}";
                var commandLine = started.Instance.CommandLine;
                Write(started.TimestampUtc, started.AlreadyRunning ? "ЕСТЬ" : "СТАРТ", ConsoleColor.Green, depth, line, commandLine);
                break;

            case ProcessStoppedEvent stopped:
                Write(
                    stopped.TimestampUtc,
                    "СТОП",
                    ConsoleColor.DarkYellow,
                    depth,
                    string.Create(CultureInfo.InvariantCulture, $"{ProcessNames.Describe(stopped.Instance)}  код={stopped.Instance.ExitCode}"));
                break;

            case FileEvent file:
                Write(file.TimestampUtc, FileKind(file), FileColor(file.Operation), depth, file.NewPath is null ? $"{file.Path}  ({Who(file.Process)})" : $"{file.Path} → {file.NewPath}  ({Who(file.Process)})");
                break;

            case RegistryEvent registry:
                var target = registry.ValueName is null ? registry.KeyPath : $"{registry.KeyPath}  [{registry.ValueName}]";
                var container = registry.Container is null ? string.Empty : $"  {{контейнер MSIX {registry.Container[..8]}}}";
                Write(
                    registry.TimestampUtc,
                    RegistryKind(registry.Operation),
                    RegistryColor(registry.Operation),
                    depth,
                    $"{target}{container}  ({Who(registry.Process)})");
                break;
        }
    }

    private static string FileKind(FileEvent file) => (file.Operation, file.IsDirectory) switch
    {
        (FileOperation.Create, true) => "ПАПКА+",
        (FileOperation.Create, false) => "ФАЙЛ+",
        (FileOperation.Write, _) => "ФАЙЛ~",
        (FileOperation.Rename, _) => "ФАЙЛ→",
        (FileOperation.Delete, _) => "ФАЙЛ×",
        _ => "ФАЙЛ?",
    };

    private static ConsoleColor FileColor(FileOperation operation) => operation switch
    {
        FileOperation.Create => ConsoleColor.Cyan,
        FileOperation.Write => ConsoleColor.DarkCyan,
        FileOperation.Rename => ConsoleColor.Blue,
        _ => ConsoleColor.Red,
    };

    private static string RegistryKind(RegistryOperation operation) => operation switch
    {
        RegistryOperation.SetValue => "РЕЕСТР=",
        RegistryOperation.DeleteValue => "РЕЕСТР×",
        RegistryOperation.DeleteKey => "КЛЮЧ×",
        RegistryOperation.CreateKey => "КЛЮЧ+",
        _ => "РЕЕСТР?",
    };

    private static ConsoleColor RegistryColor(RegistryOperation operation) => operation switch
    {
        RegistryOperation.SetValue or RegistryOperation.CreateKey => ConsoleColor.Magenta,
        _ => ConsoleColor.DarkRed,
    };

    private string Who(ProcessKey process) =>
        tree.TryGet(process, out var node)
            ? ProcessNames.Describe(node.Instance)
            : string.Create(CultureInfo.InvariantCulture, $"PID {process.Pid}");

    private static void Write(DateTime timestampUtc, string kind, ConsoleColor color, int depth, string text, string? secondLine = null)
    {
        var time = timestampUtc.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        var indent = new string(' ', Math.Min(depth, MaxIndentLevels) * 2);

        Console.Write($"{time}  ");
        Console.ForegroundColor = color;
        Console.Write(kind.PadRight(KindWidth));
        Console.ResetColor();
        Console.WriteLine($"  {indent}{text}");
        if (secondLine is not null)
        {
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"{new string(' ', TimeWidth + KindWidth + 2)}{indent}  {secondLine}");
            Console.ResetColor();
        }
    }
}
