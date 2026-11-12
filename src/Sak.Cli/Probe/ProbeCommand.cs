using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using Sak.Collectors.Etw;

namespace Sak.Cli.Probe;

/// <summary>
/// <c>sak probe</c> — живой поток событий ETW в консоли: процессы, файлы, реестр.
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
        var noFiles = new Option<bool>("--no-files")
        {
            Description = "Не собирать файловые события",
        };
        var noRegistry = new Option<bool>("--no-registry")
        {
            Description = "Не собирать события реестра",
        };

        var command = new Command("probe", "Живой поток событий процессов, файлов и реестра (нужны права администратора)")
        {
            existing,
            duration,
            noFiles,
            noRegistry,
        };
        command.SetAction(result =>
        {
            var options = new EtwCollectorOptions
            {
                Files = !result.GetValue(noFiles),
                Registry = !result.GetValue(noRegistry),
            };
            return Run(result.GetValue(existing), result.GetValue(duration), options);
        });
        return command;
    }

    private static int Run(bool showExisting, int? durationSeconds, EtwCollectorOptions options)
    {
        if (!EtwKernelCollector.IsElevated)
        {
            Console.Error.WriteLine("sak probe: нужны права администратора. Запустите терминал от имени администратора.");
            return 1;
        }

        using var collector = new EtwKernelCollector(new ConsoleEventSink(showExisting), "Sak-Probe", options);

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            collector.Stop();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => collector.Stop();

        using var timer = durationSeconds is > 0
            ? new Timer(_ => collector.Stop(), null, TimeSpan.FromSeconds(durationSeconds.Value), Timeout.InfiniteTimeSpan)
            : null;

        var categories = string.Join(", ", new[] { "процессы", options.Files ? "файлы" : null, options.Registry ? "реестр" : null }.OfType<string>());
        Console.WriteLine($"Sak probe: наблюдение ({categories}). Ctrl+C — остановка.");

        var started = Stopwatch.StartNew();
        var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
        collector.Run();
        started.Stop();

        PrintSummary(collector, started.Elapsed, cpuBefore);
        return 0;
    }

    private static void PrintSummary(EtwKernelCollector collector, TimeSpan elapsed, TimeSpan cpuBefore)
    {
        var s = collector.Stats;
        using var self = Process.GetCurrentProcess();
        var cpu = self.TotalProcessorTime - cpuBefore;
        var cpuPercent = elapsed.TotalMilliseconds > 0
            ? cpu.TotalMilliseconds / elapsed.TotalMilliseconds / Environment.ProcessorCount * 100
            : 0;

        Console.WriteLine();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
            Итог за {elapsed.TotalSeconds:0.0} с:
              запущено процессов:            {s.ProcessesStarted}
              завершено процессов:           {s.ProcessesStopped}
              работали до начала наблюдения: {s.ProcessesAlreadyRunning}
              завершения без запуска:        {s.UnknownStops}
              время создания из ядра:        {s.CreationTimeFromKernel}
              время создания из события:     {s.CreationTimeFromEvent}
              процессов без пути к файлу:    {s.ProcessesWithoutPath}
              расхождение событие/ядро:      среднее {s.AverageStartSkew.TotalMilliseconds:0.###} мс, макс. {s.MaxStartSkew.TotalMilliseconds:0.###} мс
              файловых событий:              {s.FileEvents}
              событий реестра:               {s.RegistryEvents}
              схлопнуто повторов:            {s.CoalescedEvents}
              процессов Sak (исключено):     {s.OwnProcesses}
              событий Sak (отброшено):       {s.SelfEvents}
              запись System в файлы Sak:     {s.OwnFileFlushes}
              без привязки к процессу:       {s.UnattributedEvents}
              путей в виде ядра:             {s.UnnormalizedPaths}
              записей без имени файла:       {s.UnnamedFileEvents}
              ключей реестра без имени:      {s.UnnamedRegistryEvents}
              имён ключей из перечисления:   {s.RegistryKeyRundown}
              потеряно событий ETW:          {collector.EventsLost}
              нагрузка Sak:                  CPU {cpuPercent:0.00} % (всех ядер), пик памяти {self.PeakWorkingSet64 / 1024.0 / 1024:0} МБ
            """));
    }
}
