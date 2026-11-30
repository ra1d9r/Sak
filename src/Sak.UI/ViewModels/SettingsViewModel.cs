using System.Reflection;
using System.Windows.Input;
using Sak.Core.Ipc;
using Sak.UI.Infrastructure;
using Sak.UI.Services;

namespace Sak.UI.ViewModels;

/// <summary>Настройки: служба и режим наблюдения (MOD-01…03), тема оформления, сведения о программе.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly ThemeService _theme;
    private readonly UiSettingsStore _store;
    private readonly ServiceMonitor _service;
    private string? _serviceMessage;
    private bool _busy;

    public SettingsViewModel(ThemeService theme, UiSettingsStore store, ServiceMonitor service)
    {
        _theme = theme;
        _store = store;
        _service = service;
        InstallCommand = new RelayCommand(() => _ = RunAsync(() => _service.RunInstallerAsync(install: true)), () => !_busy);
        UninstallCommand = new RelayCommand(() => _ = RunAsync(() => _service.RunInstallerAsync(install: false)), () => !_busy && _service.Installed);
        PauseCommand = new RelayCommand(
            () => _ = RunAsync(() => _service.MonitorAsync(_service.Status?.Paused == true ? "resume" : "pause")),
            () => !_busy && _service.Status is not null);
        service.Changed += (_, _) => Refresh();
    }

    public ICommand InstallCommand { get; }

    public ICommand UninstallCommand { get; }

    public ICommand PauseCommand { get; }

    public bool IsSystemTheme
    {
        get => _theme.Current == ThemeChoice.System;
        set => Select(value, ThemeChoice.System);
    }

    public bool IsLightTheme
    {
        get => _theme.Current == ThemeChoice.Light;
        set => Select(value, ThemeChoice.Light);
    }

    public bool IsDarkTheme
    {
        get => _theme.Current == ThemeChoice.Dark;
        set => Select(value, ThemeChoice.Dark);
    }

    public string ServiceState => HomeViewModel.Observation(_service.Status, _service.Installed) switch
    {
        var (state, details) => $"{state}. {details}",
    };

    public bool ServiceRunning => _service.Status is not null;

    public string InstallText => _service.Installed ? "Переустановить службу" : "Установить службу";

    public string PauseText => _service.Status?.Paused == true ? "Продолжить наблюдение" : "Пауза";

    /// <summary>Режим «только сессии» (MOD-01, по умолчанию).</summary>
    public bool IsSessionsMode
    {
        get => _service.Status?.Mode != MonitoringMode.Continuous;
        set
        {
            if (value && !IsSessionsMode)
            {
                _ = RunAsync(() => _service.MonitorAsync("sessions"));
            }
        }
    }

    /// <summary>Постоянное наблюдение — только по явному включению (MOD-01).</summary>
    public bool IsContinuousMode
    {
        get => _service.Status?.Mode == MonitoringMode.Continuous;
        set
        {
            if (value && !IsContinuousMode)
            {
                _ = RunAsync(() => _service.MonitorAsync("continuous"));
            }
        }
    }

    public string? ServiceMessage
    {
        get => _serviceMessage;
        private set
        {
            SetProperty(ref _serviceMessage, value);
            OnPropertyChanged(nameof(HasServiceMessage));
        }
    }

    public bool HasServiceMessage => !string.IsNullOrEmpty(_serviceMessage);

    public string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "неизвестна";

    public string SettingsPath => _store.FilePath;

    private async Task RunAsync(Func<Task<string?>> action)
    {
        _busy = true;
        ServiceMessage = null;
        try
        {
            ServiceMessage = await action().ConfigureAwait(true);
        }
        finally
        {
            _busy = false;
            Refresh();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(ServiceState));
        OnPropertyChanged(nameof(ServiceRunning));
        OnPropertyChanged(nameof(InstallText));
        OnPropertyChanged(nameof(PauseText));
        OnPropertyChanged(nameof(IsSessionsMode));
        OnPropertyChanged(nameof(IsContinuousMode));
    }

    private void Select(bool selected, ThemeChoice mode)
    {
        if (!selected || _theme.Current == mode)
        {
            return;
        }

        _theme.Apply(mode);
        _store.Save(_store.Load() with { Theme = mode });
        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsDarkTheme));
    }
}
