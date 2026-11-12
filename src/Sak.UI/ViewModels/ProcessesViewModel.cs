using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Sak.Collectors.Processes;
using Sak.Core.Processes;
using Sak.UI.Infrastructure;

namespace Sak.UI.ViewModels;

/// <summary>Раздел «Процессы»: снимок работающих процессов деревом, поиск и обновление (PRC-01, PRC-05, UI-03).</summary>
public sealed class ProcessesViewModel : ObservableObject
{
    private ProcessSnapshotResult? _snapshot;
    private string _searchText = string.Empty;
    private ProcessNodeViewModel? _selected;
    private bool _isLoading;
    private string _status = "Снимок процессов…";
    private string? _accessNote;

    public ProcessesViewModel()
    {
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !IsLoading);
        OpenFolderCommand = new RelayCommand(OpenFolder, () => Selected?.HasPath == true);
    }

    public ObservableCollection<ProcessNodeViewModel> Roots { get; } = [];

    public ICommand RefreshCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                Rebuild();
            }
        }
    }

    public ProcessNodeViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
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

    /// <summary>Сколько процессов показано без подробностей и почему (UI-06); <c>null</c>, если все доступны.</summary>
    public string? AccessNote
    {
        get => _accessNote;
        private set
        {
            if (SetProperty(ref _accessNote, value))
            {
                OnPropertyChanged(nameof(HasAccessNote));
            }
        }
    }

    public bool HasAccessNote => _accessNote is not null;

    public async Task RefreshAsync()
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        try
        {
            _snapshot = await Task.Run(() => ProcessSnapshot.Take()).ConfigureAwait(true);
            var count = _snapshot.Processes.Count;
            Status = $"{Format.Plural(count, "процесс", "процесса", "процессов")} · снимок {_snapshot.TakenUtc.ToLocalTime():HH:mm:ss}";
            AccessNote = _snapshot.WithoutDetails == 0
                ? null
                : $"У {Format.Plural(_snapshot.WithoutDetails, "процесса", "процессов", "процессов")} время запуска и путь недоступны без прав администратора: "
                    + "связь с родителем показана по PID и помечена «не проверена».";
            Rebuild();
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Узлы дерева; при поиске — совпавшие процессы и их предки.</summary>
    internal static List<ProcessNodeViewModel> BuildNodes(ProcessSnapshotResult snapshot, string query)
    {
        var result = new List<ProcessNodeViewModel>();
        foreach (var root in snapshot.Tree.Roots.OrderBy(r => r.Instance.ImageName, StringComparer.CurrentCultureIgnoreCase))
        {
            if (Build(root, query, snapshot.UnverifiedLinks) is { } node)
            {
                result.Add(node);
            }
        }

        return result;
    }

    private static ProcessNodeViewModel? Build(ProcessTreeNode node, string query, IReadOnlySet<ProcessKey> unverified)
    {
        var children = node.Children
            .OrderBy(c => c.Instance.CreatedUtc)
            .ThenBy(c => c.Instance.Pid)
            .Select(c => Build(c, query, unverified))
            .OfType<ProcessNodeViewModel>()
            .ToList();
        var viewModel = new ProcessNodeViewModel(node, children, unverified.Contains(node.Key));
        return query.Length == 0 || children.Count > 0 || viewModel.Matches(query) ? viewModel : null;
    }

    private void Rebuild()
    {
        if (_snapshot is null)
        {
            return;
        }

        var selectedKey = Selected?.Node.Key;
        Roots.Clear();
        foreach (var node in BuildNodes(_snapshot, _searchText.Trim()))
        {
            Roots.Add(node);
        }

        Selected = selectedKey is { } key ? Find(Roots, key) : null;
        if (Selected is not null)
        {
            Selected.IsSelected = true;
        }
    }

    private static ProcessNodeViewModel? Find(IEnumerable<ProcessNodeViewModel> nodes, ProcessKey key)
    {
        foreach (var node in nodes)
        {
            if (node.Node.Key == key)
            {
                return node;
            }

            if (Find(node.Children, key) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private void OpenFolder()
    {
        if (Selected is { HasPath: true } node && File.Exists(node.Path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{node.Path}\"") { UseShellExecute = false })?.Dispose();
        }
    }
}
