using System.CommandLine;
using System.Globalization;
using Sak.Collectors.Etw;

namespace Sak.Cli.Probe;

/// <summary>
/// <c>sak probe</c> — живой поток событий ETW в консоли (этап 3: процессы).
/// </summary>
internal static class ProbeCommand
{
    public static Command Create()
    {
        var existing = new Option<bool>("--existing")
        {
            Description = "Показать и процессы, работавшие до начала наблюдения",
        };
        var duration = new Option<int?>("--duration")
        {
            Description = "Остановиться через указанное число секунд",
        };

        var command = new Command("probe", "Живой поток событий процессов (нужны права администратора)")
        {
            existing,
            duration,
        };
        command.SetAction(result => Run(result.GetValue(existing), result.GetValue(duration)));
        return command;
    }

    private static int Run(bool showExisting, int? durationSeconds)
    {
        if (!EtwKernelCollector.IsElevated)
        {
            Console.Error.WriteLine("sak probe: нужны права администратора. Запустите терминал от имени администратора.");
            return 1;
        }

        using var collector = new EtwKernelCollector(new ConsoleEventSink(showExisting), "Sak-Probe");

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            collector.Stop();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => collector.Stop();

        using var timer = durationSeconds is > 0
            ? new Timer(_ => collector.Stop(), null, TimeSpan.FromSeconds(durationSeconds.Value), Timeout.InfiniteTimeSpan)
            : null;

        Console.WriteLine("Sak probe: наблюдение за процессами. Ctrl+C — остановка.");
        collector.Run();

        PrintSummary(collector);
        return 0;
    }

    private static void PrintSummary(EtwKernelCollector collector)
    {
        var s = collector.Stats;
        Console.WriteLine();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
            Итог:
              запущено процессов:            {s.ProcessesStarted}
              завершено процессов:           {s.ProcessesStopped}
              работали до начала наблюдения: {s.ProcessesAlreadyRunning}
              завершения без запуска:        {s.UnknownStops}
              время создания из ядра:        {s.CreationTimeFromKernel}
              время создания из события:     {s.CreationTimeFromEvent}
              расхождение событие/ядро:      среднее {s.AverageStartSkew.TotalMilliseconds:0.###} мс, макс. {s.MaxStartSkew.TotalMilliseconds:0.###} мс
              потеряно событий ETW:          {collector.EventsLost}
            """));
    }
}
