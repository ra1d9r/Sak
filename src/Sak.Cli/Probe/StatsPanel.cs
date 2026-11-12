using System.Diagnostics;
using Sak.Collectors.Etw;

namespace Sak.Cli.Probe;

/// <summary>
/// Панель <c>sak probe --stats</c>: раз в секунду перерисовывается на месте; если вывод
/// перенаправлен — печатает по строке в секунду. Вызывается из одного потока.
/// </summary>
internal sealed class StatsPanel : IDisposable
{
    private readonly EventCounters _counters;
    private readonly EtwKernelCollector _collector;
    private readonly Process _self = Process.GetCurrentProcess();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly bool _redraw = !Console.IsOutputRedirected;
    private StatsSample _previous;
    private int? _top;

    public StatsPanel(EventCounters counters, EtwKernelCollector collector)
    {
        _counters = counters;
        _collector = collector;
        _previous = Take();
    }

    public void Tick()
    {
        var current = Take();
        if (_redraw)
        {
            Draw(StatsFormatter.Panel(_previous, current, Environment.ProcessorCount));
        }
        else
        {
            Console.WriteLine(StatsFormatter.Line(_previous, current, Environment.ProcessorCount));
        }

        _previous = current;
    }

    /// <summary>Последнее обновление после остановки — если с предыдущего прошло хотя бы полсекунды.</summary>
    public void Finish()
    {
        if (_clock.Elapsed - _previous.Elapsed >= TimeSpan.FromMilliseconds(500))
        {
            Tick();
        }
    }

    public void Dispose() => _self.Dispose();

    private StatsSample Take()
    {
        _self.Refresh();
        var s = _collector.Stats;
        var counts = new long[EventCounters.KindCount];
        for (var k = 0; k < counts.Length; k++)
        {
            counts[k] = _counters.Get((EventKind)k);
        }

        return new StatsSample(
            _clock.Elapsed,
            counts,
            _counters.ShownTotal,
            s.CoalescedEvents,
            s.SelfEvents,
            s.UnattributedEvents,
            s.UnnamedFileEvents + s.UnnamedRegistryEvents,
            _collector.EventsLost,
            _self.TotalProcessorTime,
            _self.WorkingSet64,
            _self.PrivateMemorySize64);
    }

    private void Draw(IReadOnlyList<string> lines)
    {
        try
        {
            var width = Math.Max(Console.WindowWidth - 1, 20);
            if (_top is { } top)
            {
                Console.SetCursorPosition(0, top);
            }

            foreach (var line in lines)
            {
                Console.WriteLine(line.Length > width ? line[..width] : line.PadRight(width));
            }

            // Позиция считается после вывода: при первом выводе окно могло прокрутиться.
            _top ??= Console.CursorTop - lines.Count;
        }
        catch (IOException)
        {
            // Консоль недоступна для позиционирования — дальше обычный вывод строк.
            foreach (var line in lines)
            {
                Console.WriteLine(line);
            }
        }
    }
}
