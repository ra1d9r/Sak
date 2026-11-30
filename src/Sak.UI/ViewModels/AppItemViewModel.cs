using System.Windows.Media;
using Sak.Core.Catalog;
using Sak.UI.Infrastructure;

namespace Sak.UI.ViewModels;

/// <summary>Приложение в списке и в карточке.</summary>
public sealed class AppItemViewModel(InstalledApp app) : ObservableObject
{
    private ImageSource? _icon;
    private string? _folderSize;
    private bool _isComputingSize;

    public InstalledApp App { get; } = app;

    public string Name => App.Name;

    public string Subtitle => string.Join(" · ", new[] { App.Publisher, App.Version }.Where(s => !string.IsNullOrEmpty(s)));

    public string SourceShort => Format.SourceShort(App.Source);

    public string Source => Format.Source(App.Source);

    public string SourceLocation => Format.SourceLocation(App.Identity);

    public string Publisher => App.Publisher ?? "не указан";

    public string Version => App.Version ?? "не указана";

    public string InstallLocation => App.InstallLocation ?? "не указана";

    public bool HasInstallLocation => App.InstallLocation is not null;

    /// <summary>Папка установки указана, но её нет на диске (CAT-04).</summary>
    public bool InstallLocationMissing { get; } = app.InstallLocation is { } location && !System.IO.Directory.Exists(location);

    public string InstallDate => Format.Date(App.InstallDate);

    public string EstimatedSize => App.EstimatedSizeBytes is { } bytes ? Format.Size(bytes) : "не указан";

    public string UninstallCommand => App.UninstallCommand
        ?? (App.Source == AppSource.Msix ? "Пакет удаляется через «Параметры → Приложения»" : "не указана");

    public bool HasUninstallCommand => App.UninstallCommand is not null;

    public string? QuietUninstallCommand => App.QuietUninstallCommand;

    public string Installer => App.Source == AppSource.Msix ? "MSIX" : App.IsWindowsInstaller ? "Windows Installer (MSI)" : "Собственный установщик";

    public string Identity => App.Identity.ToString();

    public string? PackageFullName => App.PackageFullName;

    public string ScannedAt => App.ScannedUtc.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (SetProperty(ref _icon, value))
            {
                OnPropertyChanged(nameof(HasIcon));
            }
        }
    }

    public bool HasIcon => _icon is not null;

    /// <summary>Подсчитанный размер папки установки; <c>null</c>, пока не считали.</summary>
    public string? FolderSize
    {
        get => _folderSize;
        set => SetProperty(ref _folderSize, value);
    }

    public bool IsComputingSize
    {
        get => _isComputingSize;
        set => SetProperty(ref _isComputingSize, value);
    }

    /// <summary>Текст для поиска: название, издатель, версия.</summary>
    public bool Matches(string query) =>
        Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || (App.Publisher?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)
        || (App.Version?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
}
