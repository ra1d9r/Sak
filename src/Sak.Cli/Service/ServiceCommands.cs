using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using Sak.Core.Ipc;

namespace Sak.Cli.Service;

/// <summary><c>sak service …</c> и <c>sak monitor …</c>: установка службы, состояние, режим наблюдения.</summary>
internal static class ServiceCommands
{
    public static Command CreateService()
    {
        var install = new Command("install", "Установить и запустить службу Sak (запросит права администратора)");
        install.SetAction(_ => RunInstaller("install", "--owner", CurrentUserSid()));

        var purge = new Option<bool>("--purge") { Description = "Удалить и данные наблюдения (%ProgramData%\\Sak)" };
        var uninstall = new Command("uninstall", "Остановить и удалить службу Sak; данные сохраняются") { purge };
        uninstall.SetAction(result => result.GetValue(purge) ? RunInstaller("uninstall", "--purge") : RunInstaller("uninstall"));

        var status = new Command("status", "Состояние службы и наблюдения");
        status.SetAction((_, token) => StatusAsync(token));

        return new Command("service", "Служба Sak") { install, uninstall, status };
    }

    public static Command CreateMonitor()
    {
        var action = new Argument<string>("действие")
        {
            Description = "continuous — постоянное наблюдение, sessions — только сессии (по умолчанию), pause, resume",
        };
        action.AcceptOnlyFromAmong("continuous", "sessions", "pause", "resume");
        var command = new Command("monitor", "Режим наблюдения службы (MOD-01…03)") { action };
        command.SetAction(async (result, token) =>
        {
            try
            {
                var response = await new ServiceClient().SendAsync("monitor", new MonitorArgs(result.GetValue(action)!), token).ConfigureAwait(false);
                if (!response.Ok)
                {
                    Console.Error.WriteLine($"sak monitor: {response.Error}");
                    return 1;
                }

                Print(response.Read<ServiceStatus>());
                return 0;
            }
            catch (ServiceUnavailableException e)
            {
                Console.Error.WriteLine($"sak monitor: {e.Message}");
                return 1;
            }
        });
        return command;
    }

    private static async Task<int> StatusAsync(CancellationToken token)
    {
        try
        {
            Print(await new ServiceClient().StatusAsync(token).ConfigureAwait(false));
            return 0;
        }
        catch (ServiceUnavailableException e)
        {
            Console.Error.WriteLine(e.Message + " Установка: sak service install.");
            return 1;
        }
    }

    internal static void Print(ServiceStatus s)
    {
        var mode = s.Mode == MonitoringMode.Continuous ? "постоянное наблюдение" : "только сессии";
        var state = s.Paused
            ? "пауза — события не собираются"
            : s.Collecting
                ? string.Create(CultureInfo.CurrentCulture, $"идёт сбор событий с {s.CollectingSinceUtc?.ToLocalTime():G}")
                : "сбор не идёт (нет активных сессий)";
        Console.WriteLine(string.Create(CultureInfo.CurrentCulture, $"""
            Служба Sak {s.Version}, запущена {s.StartedUtc.ToLocalTime():G}
              режим:              {mode}
              состояние:          {state}
              активных сессий:    {s.ActiveSessions}
              записано событий:   {s.EventsWritten} (отброшено: {s.EventsDropped}, потеряно ETW: {s.EventsLost})
              база:               {s.DatabasePath}
            """));
    }

    /// <summary>Запускает <c>Sak.Service.exe</c> с правами администратора (UAC, если их нет).</summary>
    private static int RunInstaller(params string[] args)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "Sak.Service.exe");
        if (!File.Exists(exe))
        {
            Console.Error.WriteLine($"Не найден {exe}.");
            return 1;
        }

        using var identity = WindowsIdentity.GetCurrent();
        var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var info = new ProcessStartInfo(exe) { UseShellExecute = !elevated, Verb = elevated ? string.Empty : "runas" };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(info)!;
            process.WaitForExit();
            if (!elevated)
            {
                Console.WriteLine(process.ExitCode == 0 ? "Готово." : $"Не удалось (код {process.ExitCode}).");
            }

            return process.ExitCode;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            Console.Error.WriteLine("Отменено: права администратора не получены.");
            return 1;
        }
    }

    private static string CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User!.Value;
    }
}
