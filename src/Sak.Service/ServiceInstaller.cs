using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.ServiceProcess;
using Sak.Core.Ipc;

namespace Sak.Service;

/// <summary>
/// Установка и удаление службы: <c>Sak.Service.exe install --owner &lt;SID&gt;</c>,
/// <c>Sak.Service.exe uninstall [--purge]</c>. Нужны права администратора.
/// </summary>
/// <remarks>
/// Файлы службы копируются в <c>%ProgramFiles%\Sak\Service</c>: служба работает от SYSTEM,
/// и её исполняемый файл не должен лежать там, где его может подменить пользователь.
/// Данные (<c>%ProgramData%\Sak</c>) при удалении сохраняются, если не указан <c>--purge</c>.
/// </remarks>
internal static class ServiceInstaller
{
    public static string InstallDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Sak", "Service");

    public static int Run(string[] args)
    {
        using (var identity = WindowsIdentity.GetCurrent())
        {
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.Error.WriteLine("Установка и удаление службы требуют прав администратора.");
                return 1;
            }
        }

        try
        {
            return args[0] switch
            {
                "install" => Install(Option(args, "--owner")),
                "uninstall" => Uninstall(args.Contains("--purge")),
                _ => 2,
            };
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"Ошибка: {e.Message}");
            return 1;
        }
    }

    private static int Install(string? ownerSid)
    {
        if (string.IsNullOrEmpty(ownerSid))
        {
            Console.Error.WriteLine("Укажите владельца: --owner <SID пользователя>.");
            return 2;
        }

        _ = new SecurityIdentifier(ownerSid);
        StopAndDelete();

        // Копия файлов службы туда, куда пишут только администраторы.
        if (Directory.Exists(InstallDirectory))
        {
            Directory.Delete(InstallDirectory, recursive: true);
        }

        CopyDirectory(AppContext.BaseDirectory, InstallDirectory);
        var existing = File.Exists(ServiceConfig.ConfigPath) ? ServiceConfig.Load() : null;
        new ServiceConfig(ownerSid, existing?.Mode ?? MonitoringMode.Sessions).Save();

        var exe = Path.Combine(InstallDirectory, "Sak.Service.exe");
        Sc("create", ServiceProtocol.ServiceName, "binPath=", $"\"{exe}\"", "start=", "auto", "DisplayName=", "Sak");
        Sc("description", ServiceProtocol.ServiceName, "Sak: наблюдение за процессами, файлами и реестром (ETW), сессии ИИ-агентов");
        Sc("failure", ServiceProtocol.ServiceName, "reset=", "86400", "actions=", "restart/5000/restart/5000//");
        using var controller = new ServiceController(ServiceProtocol.ServiceName);
        controller.Start();
        controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        Console.WriteLine($"Служба Sak установлена в {InstallDirectory} и запущена.");
        return 0;
    }

    private static int Uninstall(bool purge)
    {
        var existed = StopAndDelete();
        if (Directory.Exists(InstallDirectory))
        {
            Directory.Delete(InstallDirectory, recursive: true);
        }

        if (purge && Directory.Exists(ServiceConfig.DataDirectory))
        {
            Directory.Delete(ServiceConfig.DataDirectory, recursive: true);
        }

        Console.WriteLine(existed
            ? purge ? "Служба Sak удалена вместе с данными." : $"Служба Sak удалена. Данные сохранены в {ServiceConfig.DataDirectory}."
            : "Служба Sak не была установлена.");
        return 0;
    }

    /// <summary>Останавливает и удаляет службу, если она есть.</summary>
    private static bool StopAndDelete()
    {
        if (!ServiceController.GetServices().Any(s => s.ServiceName.Equals(ServiceProtocol.ServiceName, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        using (var controller = new ServiceController(ServiceProtocol.ServiceName))
        {
            if (controller.Status is not ServiceControllerStatus.Stopped)
            {
                controller.Stop();
                controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
        }

        Sc("delete", ServiceProtocol.ServiceName);
        return true;
    }

    private static void Sc(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe")) { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"sc {args[0]}: код {process.ExitCode}. {output.Trim()}"));
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
