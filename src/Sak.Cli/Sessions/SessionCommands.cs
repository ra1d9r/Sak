using System.CommandLine;
using System.ComponentModel;
using System.Globalization;
using Sak.Collectors.Sessions;
using Sak.Core.Ipc;
using Sak.Core.Sessions;

namespace Sak.Cli.Sessions;

/// <summary><c>sak run -- &lt;команда&gt;</c> (CLI-01, AGT-01) и <c>sak sessions</c> (CLI-02).</summary>
internal static class SessionCommands
{
    /// <summary>Сколько ждать, пока служба закроет сессию после выхода корня (потомки, задержка событий).</summary>
    private static readonly TimeSpan FinishWait = TimeSpan.FromSeconds(30);

    public static Command CreateRun()
    {
        var command = new Argument<string[]>("команда")
        {
            Description = "Программа и её аргументы, после --: sak run -- npm install",
            Arity = ArgumentArity.OneOrMore,
        };
        var run = new Command("run", "Запустить программу в сессии наблюдения: она и все её потомки записываются службой") { command };
        run.SetAction((result, token) => RunAsync(Join(result.GetValue(command)!), token));
        return run;
    }

    /// <summary><c>sak report &lt;id|last&gt; [--out файл.md]</c> — отчёт по сессии в Markdown (CLI-02, AGT-07).</summary>
    public static Command CreateReport()
    {
        var id = new Argument<string>("сессия") { Description = "Идентификатор сессии (можно начало) или last — последняя" };
        var output = new Option<FileInfo?>("--out") { Description = "Записать отчёт в файл вместо вывода на экран" };
        var report = new Command("report", "Отчёт по сессии в Markdown: команды агента, процессы, изменения по зонам") { id, output };
        report.SetAction(async (result, token) =>
        {
            var client = new ServiceClient();
            try
            {
                var sessions = (await client.SendAsync("sessions.list", null, token).ConfigureAwait(false)).Read<List<SessionInfo>>();
                var wanted = result.GetValue(id)!;
                var matches = wanted == "last"
                    ? sessions.Take(1).ToList()
                    : sessions.Where(s => s.Session.Id.ToString().StartsWith(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count != 1)
                {
                    Console.Error.WriteLine(matches.Count == 0 ? $"sak report: сессия «{wanted}» не найдена." : $"sak report: «{wanted}» подходит к {matches.Count} сессиям — уточните.");
                    return 1;
                }

                var response = await client.SendAsync("session.report", new SessionIdArgs(matches[0].Session.Id), token).ConfigureAwait(false);
                if (!response.Ok)
                {
                    Console.Error.WriteLine($"sak report: {response.Error}");
                    return 1;
                }

                var markdown = Core.Correlation.SessionMarkdown.Render(response.Read<Core.Correlation.SessionReport>());
                if (result.GetValue(output) is { } file)
                {
                    await File.WriteAllTextAsync(file.FullName, markdown, token).ConfigureAwait(false);
                    Console.WriteLine($"Отчёт записан: {file.FullName}");
                }
                else
                {
                    Console.Write(markdown);
                }

                return 0;
            }
            catch (ServiceUnavailableException e)
            {
                Console.Error.WriteLine($"sak report: {e.Message}");
                return 1;
            }
        });
        return report;
    }

    public static Command CreateList()
    {
        var list = new Command("sessions", "Список сессий наблюдения");
        list.SetAction(async (_, token) =>
        {
            try
            {
                var sessions = (await new ServiceClient().SendAsync("sessions.list", null, token).ConfigureAwait(false)).Read<List<SessionInfo>>();
                if (sessions.Count == 0)
                {
                    Console.WriteLine("Сессий пока нет. Запуск: sak run -- <команда>.");
                    return 0;
                }

                Console.WriteLine($"{"Начало",-19}  {"Длит.",8}  {"Статус",-10}  {"Процессов",9}  {"Файлы",7}  {"Реестр",7}  Команда");
                foreach (var info in sessions)
                {
                    Console.WriteLine(Line(info));
                }

                return 0;
            }
            catch (ServiceUnavailableException e)
            {
                Console.Error.WriteLine($"sak sessions: {e.Message}");
                return 1;
            }
        });
        return list;
    }

    internal static string Join(IEnumerable<string> tokens) =>
        string.Join(' ', tokens.Select(t => t.Length == 0 || t.Contains(' ') || t.Contains('\t') ? $"\"{t}\"" : t));

    internal static string Status(SessionStatus status) => status switch
    {
        SessionStatus.Running => "идёт",
        SessionStatus.Completed => "завершена",
        SessionStatus.Interrupted => "прервана",
        _ => status.ToString(),
    };

    private static string Line(SessionInfo info)
    {
        var s = info.Session;
        var duration = (s.EndedUtc ?? DateTime.UtcNow) - s.StartedUtc;
        return string.Create(
            CultureInfo.CurrentCulture,
            $"{s.StartedUtc.ToLocalTime(),-19:g}  {duration,8:hh\\:mm\\:ss}  {Status(s.Status),-10}  {info.Processes,9}  {info.FileEvents,7}  {info.RegistryEvents,7}  {s.Command}");
    }

    private static async Task<int> RunAsync(string command, CancellationToken token)
    {
        var client = new ServiceClient();
        Session session;
        SuspendedProcess process;
        try
        {
            (session, process) = await SessionLauncher.StartAsync(client, command, Environment.CurrentDirectory, LaunchMethod.Cli, newConsole: false, token).ConfigureAwait(false);
        }
        catch (ServiceUnavailableException e)
        {
            Console.Error.WriteLine($"sak run: {e.Message} Установка: sak service install.");
            return 1;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            Console.Error.WriteLine($"sak run: {e.Message}");
            return 1;
        }

        using (process)
        {
            Console.Error.WriteLine($"Sak: сессия {session.Id} — «{command}». Программа и её потомки записываются.");

            // Ctrl+C получает и программа (общая консоль); Sak дожидается её завершения.
            Console.CancelKeyPress += (_, e) => e.Cancel = true;
            var exitCode = await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await PrintResultAsync(client, session.Id).ConfigureAwait(false);
            return exitCode;
        }
    }

    private static async Task PrintResultAsync(ServiceClient client, Guid id)
    {
        var deadline = DateTime.UtcNow + FinishWait;
        SessionInfo? info = null;
        try
        {
            do
            {
                info = (await client.SendAsync("session.get", new SessionIdArgs(id)).ConfigureAwait(false)).Read<SessionInfo>();
                if (info.Session.Status != SessionStatus.Running)
                {
                    break;
                }

                await Task.Delay(500).ConfigureAwait(false);
            }
            while (DateTime.UtcNow < deadline);
        }
        catch (ServiceUnavailableException e)
        {
            Console.Error.WriteLine($"Sak: {e.Message}");
            return;
        }

        if (info is null)
        {
            return;
        }

        var tail = info.Session.Status == SessionStatus.Running ? " Потомки программы ещё работают — сессия продолжается." : string.Empty;
        Console.Error.WriteLine(string.Create(
            CultureInfo.CurrentCulture,
            $"Sak: сессия {Status(info.Session.Status)}: процессов {info.Processes}, файловых событий {info.FileEvents}, событий реестра {info.RegistryEvents}.{tail}"));
    }
}
