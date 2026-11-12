using System.Globalization;
using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>
/// Выводит события в консоль построчно. Вызывается из потока сборщика.
/// </summary>
internal sealed class ConsoleEventSink(bool showAlreadyRunning) : IEventSink
{
    // Ключ → экземпляр: чтобы показать имя родителя и завершённого процесса. Завершённые
    // не удаляются: их события приходят и после завершения. Для диагностического вывода
    // рост словаря (тысячи процессов в час) не важен.
    private readonly Dictionary<ProcessKey, ProcessInstance> _known = [];

    public void Publish(SystemEvent systemEvent)
    {
        switch (systemEvent)
        {
            case ProcessStartedEvent started:
                _known[started.Instance.Key] = started.Instance;
                if (!started.AlreadyRunning || showAlreadyRunning)
                {
                    Write(started.TimestampUtc, started.AlreadyRunning ? "ЕСТЬ " : "СТАРТ", ConsoleColor.Green, Describe(started.Instance));
                }

                break;

            case ProcessStoppedEvent stopped:
                _known[stopped.Instance.Key] = stopped.Instance;
                Write(
                    stopped.TimestampUtc,
                    "СТОП ",
                    ConsoleColor.DarkYellow,
                    string.Create(CultureInfo.InvariantCulture, $"{Name(stopped.Instance)} [{stopped.Instance.Pid}]  код={stopped.Instance.ExitCode}"));
                break;

            case FileEvent file:
                Write(file.TimestampUtc, FileKind(file), ConsoleColor.Cyan, $"{file.Path}  ({Who(file.Process)})");
                break;

            case RegistryEvent registry:
                var target = registry.ValueName is null ? registry.KeyPath : $"{registry.KeyPath}  [{registry.ValueName}]";
                var container = registry.Container is null ? string.Empty : $"  {{контейнер MSIX {registry.Container[..8]}}}";
                Write(registry.TimestampUtc, RegistryKind(registry.Operation), ConsoleColor.Magenta, $"{target}{container}  ({Who(registry.Process)})");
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

    private static string RegistryKind(RegistryOperation operation) => operation switch
    {
        RegistryOperation.SetValue => "РЕЕСТР=",
        RegistryOperation.DeleteValue => "РЕЕСТР×",
        RegistryOperation.DeleteKey => "КЛЮЧ×",
        RegistryOperation.CreateKey => "КЛЮЧ+",
        _ => "РЕЕСТР?",
    };

    private string Who(ProcessKey process) =>
        _known.TryGetValue(process, out var instance)
            ? string.Create(CultureInfo.InvariantCulture, $"{Name(instance)} [{instance.Pid}]")
            : string.Create(CultureInfo.InvariantCulture, $"PID {process.Pid}");

    private string Describe(ProcessInstance instance)
    {
        var parent = instance.ParentKey is { } parentKey && _known.TryGetValue(parentKey, out var p)
            ? string.Create(CultureInfo.InvariantCulture, $"{Name(p)} [{p.Pid}]")
            : "родитель неизвестен";

        var line = string.Create(CultureInfo.InvariantCulture, $"{Name(instance)} [{instance.Pid}]  ← {parent}");
        return instance.CommandLine is null ? line : $"{line}\n{new string(' ', 22)}{instance.CommandLine}";
    }

    private static string Name(ProcessInstance instance) => instance.ImageName ?? "?";

    private static void Write(DateTime timestampUtc, string kind, ConsoleColor color, string text)
    {
        var time = timestampUtc.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        Console.Write($"{time}  ");
        Console.ForegroundColor = color;
        Console.Write(kind);
        Console.ResetColor();
        Console.WriteLine($"  {text}");
    }
}
