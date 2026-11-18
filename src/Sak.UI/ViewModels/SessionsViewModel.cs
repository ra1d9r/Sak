using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Sak.Collectors.Sessions;
using Sak.Core.Ipc;
using Sak.Core.Sessions;
using Sak.UI.Infrastructure;

namespace Sak.UI.ViewModels;

/// <summary>Раздел «Сессии»: новая сессия и список сессий из службы (AGT-01, AGT-02).</summary>
public sealed class SessionsViewModel : ObservableObject, IDisposable
{
    private readonly ServiceClient _client = new(TimeSpan.FromSeconds(1));
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private string _command = string.Empty;
    private string _workingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private string? _message;
    private bool _messageIsError;
    private bool _serviceAvailable = true;
    private bool _busy;

    public SessionsViewModel()
    {
        StartCommand = new RelayCommand(() => _ = StartAsync(), () => !_busy && !string.IsNullOrWhiteSpace(_command) && Directory.Exists(_workingDirectory));
        BrowseCommand = new RelayCommand(Browse);
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync());
        _timer.Tick += (_, _) => _ = RefreshAsync();
    }

    public ObservableCollection<SessionRowViewModel> Sessions { get; } = [];

    public RelayCommand StartCommand { get; }

    public RelayCommand BrowseCommand { get; }

    public RelayCommand RefreshCommand { get; }

    public string Command
    {
        get => _command;
        set => SetProperty(ref _command, value);
    }

    public string WorkingDirectory
    {
        get => _workingDirectory;
        set => SetProperty(ref _workingDirectory, value);
    }

    /// <summary>Итог последнего действия: сессия начата или почему нет.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            SetProperty(ref _message, value);
            OnPropertyChanged(nameof(HasMessage));
        }
    }

    public bool HasMessage => !string.IsNullOrEmpty(_message);

    public bool MessageIsError
    {
        get => _messageIsError;
        private set => SetProperty(ref _messageIsError, value);
    }

    public bool ServiceAvailable
    {
        get => _serviceAvailable;
        private set
        {
            SetProperty(ref _serviceAvailable, value);
            OnPropertyChanged(nameof(ServiceMissing));
        }
    }

    public bool ServiceMissing => !_serviceAvailable;

    public bool IsEmpty => _serviceAvailable && Sessions.Count == 0;

    /// <summary>Страница показана: обновлять список раз в 3 с.</summary>
    public void Activate()
    {
        _ = RefreshAsync();
        _timer.Start();
    }

    public void Deactivate() => _timer.Stop();

    public void Dispose() => _timer.Stop();

    private void Browse()
    {
        var dialog = new OpenFolderDialog { Title = "Рабочая папка сессии", InitialDirectory = Directory.Exists(_workingDirectory) ? _workingDirectory : null };
        if (dialog.ShowDialog() == true)
        {
            WorkingDirectory = dialog.FolderName;
        }
    }

    private async Task StartAsync()
    {
        _busy = true;
        try
        {
            var (session, process) = await SessionLauncher.StartAsync(_client, _command, _workingDirectory, LaunchMethod.Window, newConsole: true).ConfigureAwait(true);

            // Процесс работает сам по себе; дескриптор больше не нужен.
            process.Dispose();
            MessageIsError = false;
            Message = string.Create(CultureInfo.CurrentCulture, $"Сессия начата: «{session.Command}» в {session.WorkingDirectory}. Программа открыта в своём окне.");
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (ServiceUnavailableException e)
        {
            ServiceAvailable = false;
            ShowError(e.Message);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or IOException or ArgumentException)
        {
            ShowError($"Не удалось начать сессию: {e.Message}");
        }
        finally
        {
            _busy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void ShowError(string text)
    {
        MessageIsError = true;
        Message = text;
    }

    private async Task RefreshAsync()
    {
        try
        {
            var list = (await _client.SendAsync("sessions.list").ConfigureAwait(true)).Read<List<SessionInfo>>();
            ServiceAvailable = true;
            Sessions.Clear();
            foreach (var info in list)
            {
                Sessions.Add(new SessionRowViewModel(info));
            }
        }
        catch (ServiceUnavailableException)
        {
            ServiceAvailable = false;
            Sessions.Clear();
        }

        OnPropertyChanged(nameof(IsEmpty));
    }
}

/// <summary>Строка списка сессий.</summary>
public sealed class SessionRowViewModel(SessionInfo info)
{
    public Guid Id => info.Session.Id;

    public string Started => info.Session.StartedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public string Duration => ((info.Session.EndedUtc ?? DateTime.UtcNow) - info.Session.StartedUtc).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);

    public string Status => info.Session.Status switch
    {
        SessionStatus.Running => "идёт",
        SessionStatus.Completed => info.Session.ExitCode is { } code ? $"завершена ({code})" : "завершена",
        SessionStatus.Interrupted => "прервана",
        _ => info.Session.Status.ToString(),
    };

    public bool IsRunning => info.Session.Status == SessionStatus.Running;

    public string Program => info.Session.Program;

    public string Command => info.Session.Command;

    public string WorkingDirectory => info.Session.WorkingDirectory;

    public string LaunchMethod => info.Session.LaunchMethod switch
    {
        Core.Sessions.LaunchMethod.Cli => "sak run",
        Core.Sessions.LaunchMethod.Window => "окно",
        Core.Sessions.LaunchMethod.Attach => "подключение",
        _ => info.Session.LaunchMethod.ToString(),
    };

    public long Processes => info.Processes;

    public long FileEvents => info.FileEvents;

    public long RegistryEvents => info.RegistryEvents;
}
