using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.ServiceProcess;
using System.Windows.Threading;
using Sak.Core.Ipc;

namespace Sak.UI.Services;

/// <summary>
/// Состояние службы Sak для окна: опрос раз в 3 с, установка и удаление (UI-01).
/// Живёт в потоке интерфейса.
/// </summary>
public sealed class ServiceMonitor
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _polling;

    public ServiceMonitor()
    {
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    /// <summary>Новое состояние: <see cref="Status"/>, <see cref="Installed"/>.</summary>
    public event EventHandler? Changed;

    public ServiceClient Client { get; } = new(TimeSpan.FromSeconds(1));

    /// <summary>Ответ службы; <c>null</c> — служба не отвечает.</summary>
    public ServiceStatus? Status { get; private set; }

    /// <summary>Служба зарегистрирована в Windows (может быть остановлена).</summary>
    public bool Installed { get; private set; }

    public async Task RefreshAsync()
    {
        if (_polling)
        {
            return;
        }

        _polling = true;
        try
        {
            Installed = await Task.Run(IsInstalled).ConfigureAwait(true);
            try
            {
                Status = await Client.StatusAsync().ConfigureAwait(true);
            }
            catch (Exception e) when (e is ServiceUnavailableException or InvalidDataException or System.Text.Json.JsonException)
            {
                Status = null;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>Отправляет команду <c>monitor</c> и обновляет состояние. Возвращает текст ошибки или <c>null</c>.</summary>
    public async Task<string?> MonitorAsync(string action)
    {
        try
        {
            var response = await Client.SendAsync("monitor", new MonitorArgs(action)).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
            return response.Ok ? null : response.Error;
        }
        catch (ServiceUnavailableException e)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// Устанавливает или удаляет службу: <c>Sak.Service.exe install|uninstall</c> с запросом прав
    /// администратора (UAC). Возвращает текст ошибки или <c>null</c>.
    /// </summary>
    public async Task<string?> RunInstallerAsync(bool install)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "Sak.Service.exe");
        if (!File.Exists(exe))
        {
            return $"Не найден {exe}.";
        }

        string sid;
        using (var identity = WindowsIdentity.GetCurrent())
        {
            sid = identity.User!.Value;
        }

        var info = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        info.ArgumentList.Add(install ? "install" : "uninstall");
        if (install)
        {
            info.ArgumentList.Add("--owner");
            info.ArgumentList.Add(sid);
        }

        try
        {
            using var process = Process.Start(info)!;
            await process.WaitForExitAsync().ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
            return process.ExitCode == 0 ? null : $"Установщик службы завершился с кодом {process.ExitCode}.";
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return "Отменено: права администратора не получены.";
        }
        catch (Win32Exception e)
        {
            return e.Message;
        }
    }

    private static bool IsInstalled()
    {
        try
        {
            return ServiceController.GetServices().Any(s =>
            {
                using (s)
                {
                    return s.ServiceName.Equals(ServiceProtocol.ServiceName, StringComparison.OrdinalIgnoreCase);
                }
            });
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
