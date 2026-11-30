using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Sak.Collectors.Catalog;
using Sak.Core.Catalog;
using Sak.UI.Infrastructure;
using Sak.UI.Services;

namespace Sak.UI.ViewModels;

/// <summary>Раздел «Приложения»: каталог с поиском, фильтром по источнику, сортировкой и карточкой (CAT-01…03, UI-02).</summary>
public sealed class AppsViewModel : ObservableObject, IDisposable
{
    private readonly CatalogService _catalog;
    private readonly ObservableCollection<AppItemViewModel> _items = [];
    private string _searchText = string.Empty;
    private Choice<AppSource?> _source;
    private Choice<string> _sort;
    private AppItemViewModel? _selected;
    private bool _isLoading;
    private string _status = "Каталог загружается…";
    private string? _problems;
    private CancellationTokenSource? _sizeCancellation;

    public AppsViewModel(CatalogService catalog)
    {
        _catalog = catalog;
        Sources =
        [
            new("Все источники", null),
            new("Программы (Uninstall)", AppSource.UninstallMachine),
            new("Microsoft Store", AppSource.Msix),
        ];
        Sorts =
        [
            new("По названию", nameof(AppItemViewModel.Name)),
            new("По издателю", nameof(AppItemViewModel.Publisher)),
            new("Сначала новые", "InstallDate"),
            new("Сначала большие", "Size"),
        ];
        _source = Sources[0];
        _sort = Sorts[0];

        View = CollectionViewSource.GetDefaultView(_items);
        View.Filter = Filter;
        ApplySort();

        RefreshCommand = new RelayCommand(() => _ = LoadAsync(refresh: true), () => !IsLoading);
        OpenFolderCommand = new RelayCommand(OpenFolder, () => Selected?.HasInstallLocation == true);
        CopyUninstallCommand = new RelayCommand(CopyUninstall, () => Selected?.HasUninstallCommand == true);
        ComputeSizeCommand = new RelayCommand(() => _ = ComputeSizeAsync(), () => Selected is { HasInstallLocation: true, IsComputingSize: false });
    }

    public ICollectionView View { get; }

    public IReadOnlyList<Choice<AppSource?>> Sources { get; }

    public IReadOnlyList<Choice<string>> Sorts { get; }

    public ICommand RefreshCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public ICommand CopyUninstallCommand { get; }

    public ICommand ComputeSizeCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                View.Refresh();
            }
        }
    }

    public Choice<AppSource?> SelectedSource
    {
        get => _source;
        set
        {
            if (SetProperty(ref _source, value))
            {
                View.Refresh();
            }
        }
    }

    public Choice<string> SelectedSort
    {
        get => _sort;
        set
        {
            if (SetProperty(ref _sort, value))
            {
                ApplySort();
            }
        }
    }

    public AppItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                _sizeCancellation?.Cancel();
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => _selected is not null;

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>Записи, которые не удалось прочитать; <c>null</c>, если всё прочитано (UI-06).</summary>
    public string? Problems
    {
        get => _problems;
        private set
        {
            if (SetProperty(ref _problems, value))
            {
                OnPropertyChanged(nameof(HasProblems));
            }
        }
    }

    public bool HasProblems => _problems is not null;

    public async Task LoadAsync(bool refresh = false)
    {
        if (IsLoading || (!refresh && _items.Count > 0))
        {
            return;
        }

        IsLoading = true;
        Status = "Каталог загружается…";
        try
        {
            var scan = await _catalog.GetAsync(refresh).ConfigureAwait(true);
            var selectedId = Selected?.App.Identity;
            _items.Clear();
            foreach (var app in scan.Apps)
            {
                _items.Add(new AppItemViewModel(app));
            }

            Selected = _items.FirstOrDefault(i => i.App.Identity == selectedId);
            Status = Summary(scan);
            Problems = scan.Problems.Count == 0
                ? null
                : $"Не удалось прочитать {Format.Plural(scan.Problems.Count, "запись", "записи", "записей")}: {string.Join("; ", scan.Problems.Take(3))}";
            _ = LoadIconsAsync([.. _items]);
        }
        finally
        {
            IsLoading = false;
        }
    }

    public void Dispose()
    {
        _sizeCancellation?.Cancel();
        _sizeCancellation?.Dispose();
    }

    internal static string Summary(CatalogScan scan)
    {
        var store = scan.CountBy(AppSource.Msix);
        var programs = scan.Apps.Count - store;
        return $"{Format.Plural(scan.Apps.Count, "приложение", "приложения", "приложений")}: "
            + $"{Format.Plural(programs, "программа", "программы", "программ")} и {store} из Microsoft Store · "
            + $"обновлено {scan.ScannedUtc.ToLocalTime():HH:mm}";
    }

    private static async Task LoadIconsAsync(IReadOnlyList<AppItemViewModel> items)
    {
        foreach (var item in items)
        {
            var icon = await Task.Run(() => IconLoader.TryLoad(item.App.IconPath)).ConfigureAwait(true);
            item.Icon = icon;
        }
    }

    private bool Filter(object item)
    {
        if (item is not AppItemViewModel app)
        {
            return false;
        }

        var source = _source.Value;
        var sourceMatches = source switch
        {
            null => true,
            AppSource.Msix => app.App.Source == AppSource.Msix,
            _ => app.App.Source != AppSource.Msix,
        };
        return sourceMatches && (_searchText.Length == 0 || app.Matches(_searchText.Trim()));
    }

    private void ApplySort()
    {
        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            switch (_sort.Value)
            {
                case "InstallDate":
                    View.SortDescriptions.Add(new SortDescription("App.InstallDate", ListSortDirection.Descending));
                    break;
                case "Size":
                    View.SortDescriptions.Add(new SortDescription("App.EstimatedSizeBytes", ListSortDirection.Descending));
                    break;
                default:
                    View.SortDescriptions.Add(new SortDescription(_sort.Value, ListSortDirection.Ascending));
                    break;
            }

            View.SortDescriptions.Add(new SortDescription(nameof(AppItemViewModel.Name), ListSortDirection.Ascending));
        }
    }

    private void OpenFolder()
    {
        if (Selected?.App.InstallLocation is { } path && Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false })?.Dispose();
        }
    }

    private void CopyUninstall()
    {
        if (Selected?.App.UninstallCommand is { } command)
        {
            Clipboard.SetText(command);
        }
    }

    private async Task ComputeSizeAsync()
    {
        if (Selected is not { App.InstallLocation: { } path } item)
        {
            return;
        }

        if (!Directory.Exists(path))
        {
            item.FolderSize = "папка не найдена";
            return;
        }

        _sizeCancellation?.Cancel();
        _sizeCancellation?.Dispose();
        _sizeCancellation = new CancellationTokenSource();
        var token = _sizeCancellation.Token;
        item.IsComputingSize = true;
        item.FolderSize = "считается…";
        try
        {
            var result = await Task.Run(() => FolderSize.Compute(path, token), token).ConfigureAwait(true);
            var files = Format.Plural(result.Files, "файл", "файла", "файлов");
            item.FolderSize = result.Incomplete
                ? $"не меньше {Format.Size(result.Bytes)} ({files}; часть папок недоступна)"
                : $"{Format.Size(result.Bytes)} ({files})";
        }
        catch (OperationCanceledException)
        {
            item.FolderSize = null;
        }
        finally
        {
            item.IsComputingSize = false;
        }
    }
}

/// <summary>Пункт выпадающего списка: подпись и значение.</summary>
public sealed record Choice<T>(string Label, T Value)
{
    public override string ToString() => Label;
}
