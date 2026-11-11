using System.Globalization;
using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>
/// Выводит события в консоль построчно. Вызывается из потока сборщика.
/// </summary>
internal sealed class ConsoleEventSink(bool showAlreadyRunning) : IEventSink
{
    // Ключ → экземпляр: чтобы показать имя родителя и завершённого процесса.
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
                _known.Remove(stopped.Instance.Key);
                Write(
                    stopped.TimestampUtc,
                    "СТОП ",
                    ConsoleColor.DarkYellow,
                    string.Create(CultureInfo.InvariantCulture, $"{Name(stopped.Instance)} [{stopped.Instance.Pid}]  код={stopped.Instance.ExitCode}"));
                break;
        }
    }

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
