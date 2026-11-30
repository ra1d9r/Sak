using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Sak.Collectors.Processes;
using Sak.Core.Ipc;
using Sak.Core.Processes;
using Sak.UI.Services;
using Sak.UI.Infrastructure;

namespace Sak.UI.ViewModels;

/// <summary>Раздел «Процессы»: снимок работающих процессов деревом, поиск и обновление (PRC-01, PRC-05, UI-03).</summary>
public sealed class ProcessesViewModel : ObservableObject
{
    private static readonly IReadOnlyDictionary<ProcessKey, LiveProcess> NoLive = new Dictionary<ProcessKey, LiveProcess>();
    private readonly ServiceMonitor? _service;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private ProcessSnapshotResult? _snapshot;
    private IReadOnlyDictionary<ProcessKey, LiveProcess> _live = NoLive;
    private bool _autoRefresh = true;
    private bool _active;
    private string _searchText = string.Empty;
    private ProcessNodeViewModel? _selected;
    private bool _isLoading;
    private string _status = "Снимок процессов…";
    private string? _accessNote;

    /// <param name="service">Служба: пока она собирает события, дерево строится по её данным.</param>
    public ProcessesViewModel(ServiceMonitor? service = null)
    {
        _service = service;
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !IsLoading);
        OpenFolderCommand = new RelayCommand(OpenFolder, () => Selected?.HasPath == true);
        _timer.Tick += (_, _) => _ = RefreshAsync(quiet: true);
    }

    /// <summary>Перед перестройкой дерева (страница запоминает прокрутку).</summary>
    public event EventHandler? Rebuilding;

    /// <summary>После перестройки дерева.</summary>
    public event EventHandler? Rebuilt;

    /// <summary>Обновлять дерево раз в 3 с, пока раздел открыт.</summary>
    public bool AutoRefresh
    {
        get => _autoRefresh;
        set
        {
            if (SetProperty(ref _autoRefresh, value))
            {
                _timer.IsEnabled = value && _active;
            }
        }
    }

    public void Activate()
    {
        _active = true;
        _timer.IsEnabled = _autoRefresh;
        _ = RefreshAsync();
    }

    public void Deactivate()
    {
        _active = false;
        _timer.Stop();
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

    /// <param name="quiet">Автообновление: дерево не перестраивается, если набор процессов не изменился.</param>
    public async Task RefreshAsync(bool quiet = false)
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        try
        {
            var (snapshot, live) = await TakeAsync().ConfigureAwait(true);
            if (quiet && _snapshot is not null && SameProcesses(_snapshot, snapshot))
            {
                return;
            }

            _snapshot = snapshot;
            _live = live;
            var count = _snapshot.Processes.Count;
            var source = live.Count > 0 ? "данные службы" : "снимок";
            Status = $"{Format.Plural(count, "процесс", "процесса", "процессов")} · {source} {_snapshot.TakenUtc.ToLocalTime():HH:mm:ss}"
                + (_autoRefresh ? " · обновляется каждые 3 с" : string.Empty);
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

    /// <summary>Процессы глазами службы в виде снимка: время создания известно у всех, связи проверены.</summary>
    internal static ProcessSnapshotResult FromService(IReadOnlyList<LiveProcess> processes, DateTime takenUtc) =>
        ProcessSnapshot.Build(
            processes.Select(p => new RawProcess(
                p.Key.Pid,
                p.ParentPid ?? 0,
                Path.GetFileName(p.ImagePath) is { Length: > 0 } name ? name : "?",
                p.Key.CreatedUtc,
                p.ImagePath)),
            takenUtc);

    /// <summary>Узлы дерева; при поиске — совпавшие процессы и их предки.</summary>
    internal static List<ProcessNodeViewModel> BuildNodes(ProcessSnapshotResult snapshot, string query, IReadOnlyDictionary<ProcessKey, LiveProcess>? live = null)
    {
        live ??= NoLive;
        var result = new List<ProcessNodeViewModel>();
        foreach (var root in snapshot.Tree.Roots.OrderBy(r => r.Instance.ImageName, StringComparer.CurrentCultureIgnoreCase))
        {
            if (Build(root, query, snapshot.UnverifiedLinks, live, snapshot.TakenUtc) is { } node)
            {
                result.Add(node);
            }
        }

        return result;
    }

    private static ProcessNodeViewModel? Build(ProcessTreeNode node, string query, IReadOnlySet<ProcessKey> unverified, IReadOnlyDictionary<ProcessKey, LiveProcess> live, DateTime nowUtc)
    {
        var children = node.Children
            .OrderBy(c => c.Instance.CreatedUtc)
            .ThenBy(c => c.Instance.Pid)
            .Select(c => Build(c, query, unverified, live, nowUtc))
            .OfType<ProcessNodeViewModel>()
            .ToList();
        var viewModel = new ProcessNodeViewModel(node, children, unverified.Contains(node.Key), live.GetValueOrDefault(node.Key), nowUtc);
        return query.Length == 0 || children.Count > 0 || viewModel.Matches(query) ? viewModel : null;
    }

    private void Rebuild()
    {
        if (_snapshot is null)
        {
            return;
        }

        var selectedKey = Selected?.Node.Key;
        var collapsed = new HashSet<ProcessKey>();
        CollectCollapsed(Roots, collapsed);
        Rebuilding?.Invoke(this, EventArgs.Empty);
        Roots.Clear();
        foreach (var node in BuildNodes(_snapshot, _searchText.Trim(), _live))
        {
            Restore(node, collapsed);
            Roots.Add(node);
        }

        Rebuilt?.Invoke(this, EventArgs.Empty);

        Selected = selectedKey is { } key ? Find(Roots, key) : null;
        if (Selected is not null)
        {
            Selected.IsSelected = true;
        }
    }

    private async Task<(ProcessSnapshotResult Snapshot, IReadOnlyDictionary<ProcessKey, LiveProcess> Live)> TakeAsync()
    {
        if (_service?.Status is { Collecting: true })
        {
            try
            {
                var list = (await _service.Client.SendAsync("processes").ConfigureAwait(true)).Read<ProcessList>();
                if (list.Collecting && list.Processes.Count > 0)
                {
                    var now = DateTime.UtcNow;
                    var snapshot = await Task.Run(() => FromService(list.Processes, now)).ConfigureAwait(true);
                    return (snapshot, list.Processes.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First()));
                }
            }
            catch (Exception e) when (e is ServiceUnavailableException or InvalidDataException or System.Text.Json.JsonException)
            {
                // Служба не ответила — свой снимок.
            }
        }

        return (await Task.Run(() => ProcessSnapshot.Take()).ConfigureAwait(true), NoLive);
    }

    private static bool SameProcesses(ProcessSnapshotResult a, ProcessSnapshotResult b) =>
        a.Processes.Count == b.Processes.Count && a.Processes.Select(p => p.Key).ToHashSet().SetEquals(b.Processes.Select(p => p.Key));

    private static void CollectCollapsed(IEnumerable<ProcessNodeViewModel> nodes, HashSet<ProcessKey> collapsed)
    {
        foreach (var node in nodes)
        {
            if (!node.IsExpanded)
            {
                collapsed.Add(node.Node.Key);
            }

            CollectCollapsed(node.Children, collapsed);
        }
    }

    private static void Restore(ProcessNodeViewModel node, HashSet<ProcessKey> collapsed)
    {
        node.IsExpanded = !collapsed.Contains(node.Node.Key);
        foreach (var child in node.Children)
        {
            Restore(child, collapsed);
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
