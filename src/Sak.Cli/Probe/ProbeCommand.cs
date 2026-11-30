using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Sak.Collectors.Etw;

namespace Sak.Cli.Probe;

/// <summary>
/// <c>sak probe</c> — живой поток событий ETW в консоли: процессы, файлы, реестр.
/// </summary>
internal static class ProbeCommand
{
    /// <summary>
    /// Сколько ждать после завершения программы и всех её потомков (<c>--run</c>), прежде чем
    /// остановиться: события ETW приходят с задержкой до секунды.
    /// </summary>
    private static readonly TimeSpan RunFinishGrace = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(10);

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
        var tree = new Option<bool>("--tree")
        {
            Description = "В конце вывести дерево процессов, запущенных за время наблюдения",
        };
        var run = new Option<string?>("--run")
        {
            Description = "Запустить команду и показать только её дерево процессов и их события; "
                + "наблюдение заканчивается, когда программа и все её потомки завершились",
        };
        var attach = new Option<int?>("--attach")
        {
            Description = "Наблюдать за уже работающим процессом с этим PID и его потомками, запущенными за время наблюдения",
        };
        var output = new Option<FileInfo?>("--out")
        {
            Description = "Записывать поток событий в файл JSON Lines",
        };
        var stats = new Option<bool>("--stats")
        {
            Description = "Вместо потока событий — статистика раз в секунду: события в секунду по видам, потери, нагрузка Sak",
        };

        var report = new Option<FileInfo?>("--report")
        {
            Description = "В конце записать отчёт замера (JSON): нагрузка Sak, события в секунду, потери, доля процесса System, изменённые файлы",
        };
        var label = new Option<string?>("--label")
        {
            Description = "Название замера в отчёте",
        };

        var command = new Command("probe", "Живой поток событий процессов, файлов и реестра (нужны права администратора)")
        {
            existing,
            duration,
            noFiles,
            noRegistry,
            tree,
            run,
            attach,
            output,
            stats,
            report,
            label,
        };
        command.SetAction(result =>
        {
            var settings = new ProbeSettings(
                result.GetValue(existing),
                result.GetValue(duration),
                result.GetValue(tree),
                result.GetValue(run),
                result.GetValue(attach),
                result.GetValue(output)?.FullName,
                result.GetValue(stats),
                result.GetValue(report)?.FullName,
                result.GetValue(label),
                new EtwCollectorOptions
                {
                    Files = !result.GetValue(noFiles),
                    Registry = !result.GetValue(noRegistry),
                });
            return Run(settings);
        });
        return command;
    }

    private static int Run(ProbeSettings settings)
    {
        if (!EtwKernelCollector.IsElevated)
        {
            Console.Error.WriteLine("sak probe: нужны права администратора. Запустите терминал от имени администратора.");
            return 1;
        }

        if (settings.Run is { } runCommand && string.IsNullOrWhiteSpace(runCommand))
        {
            Console.Error.WriteLine("sak probe: после --run укажите команду.");
            return 1;
        }

        if (settings.Run is not null && settings.AttachPid is not null)
        {
            Console.Error.WriteLine("sak probe: --run и --attach вместе не используются.");
            return 1;
        }

        Process? attached = null;
        if (settings.AttachPid is { } attachPid)
        {
            try
            {
                attached = Process.GetProcessById(attachPid);
            }
            catch (ArgumentException)
            {
                Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"sak probe: процесса с PID {attachPid} нет."));
                return 1;
            }
        }

        var view = new ProbeView(settings.ShowExisting, settings.Run is null ? null : Environment.ProcessId, settings.AttachPid);
        var outputs = new List<IProbeOutput>();
        if (!settings.Stats)
        {
            outputs.Add(new ConsoleEventSink(view.Tree));
        }

        using var jsonl = settings.OutPath is null ? null : new JsonlEventSink(settings.OutPath, view.Tree);
        if (jsonl is not null)
        {
            outputs.Add(jsonl);
        }

        var counters = settings.Stats || settings.ReportPath is not null ? new EventCounters() : null;
        EtwKernelCollector? created = null;
        using var report = settings.ReportPath is null
            ? null
            : new ProbeReport(counters!, () => created?.EventsLost ?? 0, Environment.CurrentDirectory);
        using var collector = new EtwKernelCollector(new ProbeSink(view, outputs, counters, report), "Sak-Probe", settings.Collector);
        created = collector;
        if (report is not null)
        {
            collector.UnnamedFileWrite = report.ObserveUnnamedWrite;
        }
        if (settings.OutPath is not null)
        {
            collector.ExcludeOwnFile(settings.OutPath);
        }

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            collector.Stop();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => collector.Stop();

        using var timer = settings.DurationSeconds is > 0
            ? new Timer(_ => collector.Stop(), null, TimeSpan.FromSeconds(settings.DurationSeconds.Value), Timeout.InfiniteTimeSpan)
            : null;

        var categories = string.Join(", ", new[] { "процессы", settings.Collector.Files ? "файлы" : null, settings.Collector.Registry ? "реестр" : null }.OfType<string>());
        Console.WriteLine(settings.Run is not null
            ? $"Sak probe: наблюдение за «{settings.Run}» ({categories}). Ctrl+C — остановка."
            : attached is not null
                ? string.Create(CultureInfo.InvariantCulture, $"Sak probe: наблюдение за {attached.ProcessName} [{attached.Id}] и его потомками ({categories}). Ctrl+C — остановка.")
                : $"Sak probe: наблюдение ({categories}). Ctrl+C — остановка.");

        using var panel = settings.Stats ? new StatsPanel(counters!, collector) : null;
        var startedUtc = DateTime.UtcNow;
        var started = Stopwatch.StartNew();
        var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
        var collectorThread = new Thread(collector.Run) { Name = "Sak ETW", IsBackground = true };
        collectorThread.Start();

        using var target = settings.Run is null ? attached : LaunchTarget(collector, settings.Run);
        if (settings.Run is not null && target is null)
        {
            collector.Stop();
            collectorThread.Join();
            return 1;
        }

        WaitForCollector(collectorThread, collector, view, target, panel, report);
        started.Stop();
        panel?.Finish();

        if (settings.PrintTree || target is not null)
        {
            ProcessTreePrinter.Print(view, Console.Out);
        }

        if (target is not null)
        {
            var live = view.LiveInScope;
            var descendants = live > 0
                ? string.Create(CultureInfo.InvariantCulture, $" Процессов её дерева ещё работает: {live}.")
                : string.Empty;
            Console.WriteLine(target.HasExited
                ? string.Create(CultureInfo.InvariantCulture, $"Программа завершилась с кодом {ExitCodeOf(target)}.{descendants}")
                : $"Программа ещё работает: наблюдение остановлено раньше.{descendants}");
        }

        if (jsonl is not null)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Записано событий в {settings.OutPath}: {jsonl.Written}"));
        }

        PrintSummary(collector, started.Elapsed, cpuBefore);
        if (report is not null)
        {
            report.Write(settings.ReportPath!, new ReportContext(
                settings.Label,
                startedUtc,
                settings.Run,
                settings.Collector.Files,
                settings.Collector.Registry,
                target is { HasExited: true } ? ExitCodeOf(target) : null,
                started.Elapsed,
                cpuBefore),
                view);
            Console.WriteLine($"Отчёт замера: {settings.ReportPath}");
        }

        return 0;
    }

    /// <summary>Код завершения; у процесса, к которому Sak подключился (<c>--attach</c>), может быть недоступен.</summary>
    private static int? ExitCodeOf(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static Process? LaunchTarget(EtwKernelCollector collector, string command)
    {
        // Программа запускается, только когда сессия уже доставляет события, — иначе её запуск
        // и первые действия могли бы пройти мимо наблюдения.
        if (!collector.Ready.Wait(ReadyTimeout))
        {
            Console.Error.WriteLine("sak probe: сессия ETW не начала доставлять события.");
            return null;
        }

        try
        {
            return TargetLauncher.Start(command);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            Console.Error.WriteLine($"sak probe: не удалось запустить «{command}»: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Ждёт окончания сбора, раз в секунду обновляя панель <c>--stats</c>. В режиме <c>--run</c>
    /// останавливает сбор, когда программа и все её потомки завершились и прошла пауза
    /// на запоздавшие события.
    /// </summary>
    private static void WaitForCollector(Thread collectorThread, EtwKernelCollector collector, ProbeView view, Process? target, StatsPanel? panel, ProbeReport? report)
    {
        long? finishedSince = null;
        var lastTick = Stopwatch.GetTimestamp();
        while (!collectorThread.Join(TimeSpan.FromMilliseconds(100)))
        {
            if ((panel is not null || report is not null) && Stopwatch.GetElapsedTime(lastTick) >= TimeSpan.FromSeconds(1))
            {
                lastTick = Stopwatch.GetTimestamp();
                panel?.Tick();
                report?.Sample();
            }

            if (target is null)
            {
                continue;
            }

            if (target.HasExited && view.LiveInScope == 0)
            {
                finishedSince ??= Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(finishedSince.Value) >= RunFinishGrace)
                {
                    collector.Stop();
                }
            }
            else
            {
                finishedSince = null;
            }
        }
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
              записей без имени файла:       {s.UnnamedFileEvents} (имя найдено позже: {s.UnnamedFileEventsResolved})
              переименований с новым именем: {s.RenamesWithNewName}, без него: {s.RenamesWithoutNewName}
              ключей реестра без имени:      {s.UnnamedRegistryEvents}
              имён ключей из перечисления:   {s.RegistryKeyRundown}
              потеряно событий ETW:          {collector.EventsLost}
              нагрузка Sak:                  CPU {cpuPercent:0.00} % (всех ядер), пик памяти {self.PeakWorkingSet64 / 1024.0 / 1024:0} МБ
            """));
    }

    private sealed record ProbeSettings(
        bool ShowExisting,
        int? DurationSeconds,
        bool PrintTree,
        string? Run,
        int? AttachPid,
        string? OutPath,
        bool Stats,
        string? ReportPath,
        string? Label,
        EtwCollectorOptions Collector);
}
