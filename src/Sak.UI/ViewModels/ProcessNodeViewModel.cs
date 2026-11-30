using System.Globalization;
using Sak.Collectors.Processes;
using Sak.Core.Ipc;
using Sak.Core.Processes;
using Sak.UI.Infrastructure;

namespace Sak.UI.ViewModels;

/// <summary>Процесс в дереве раздела «Процессы».</summary>
/// <param name="unverifiedLink">Связь с родителем взята по PID без проверки времени создания.</param>
/// <param name="live">Сведения службы о процессе (командная строка, сессия); <c>null</c> — снимок окна.</param>
/// <param name="nowUtc">Время снимка: процессы моложе 30 с помечаются как новые.</param>
public sealed class ProcessNodeViewModel(
    ProcessTreeNode node,
    IReadOnlyList<ProcessNodeViewModel> children,
    bool unverifiedLink,
    LiveProcess? live = null,
    DateTime? nowUtc = null) : ObservableObject
{
    private static readonly TimeSpan NewFor = TimeSpan.FromSeconds(30);

    private bool _isExpanded = true;
    private bool _isSelected;

    public ProcessTreeNode Node { get; } = node;

    public IReadOnlyList<ProcessNodeViewModel> Children { get; } = children;

    public string Name => Node.Instance.ImageName ?? "?";

    public int Pid => Node.Instance.Pid;

    public string PidText => Pid.ToString(CultureInfo.InvariantCulture);

    public bool HasDetails => Node.Instance.CreatedUtc != ProcessSnapshot.UnknownCreation;

    public string Path => HasDetails && System.IO.Path.IsPathFullyQualified(Node.Instance.ImagePath ?? string.Empty)
        ? Node.Instance.ImagePath!
        : "недоступен без прав администратора";

    public bool HasPath => HasDetails && System.IO.Path.IsPathFullyQualified(Node.Instance.ImagePath ?? string.Empty);

    public string Started => HasDetails
        ? Node.Instance.CreatedUtc.ToLocalTime().ToString("G", CultureInfo.CurrentCulture)
        : "недоступно без прав администратора";

    public bool UnverifiedLink { get; } = unverifiedLink && node.Parent is not null;

    /// <summary>Запущен меньше 30 с назад.</summary>
    public bool IsNew { get; } = nowUtc is { } now && node.Instance.CreatedUtc != ProcessSnapshot.UnknownCreation && now - node.Instance.CreatedUtc < NewFor;

    /// <summary>Процесс сессии наблюдения.</summary>
    public bool InSession { get; } = live?.SessionId is not null;

    public string CommandLine { get; } = live?.CommandLine ?? "видна, пока служба Sak собирает события";

    public bool HasCommandLine { get; } = live?.CommandLine is not null;

    public string Parent => Node.Parent is { } parent
        ? UnverifiedLink
            ? string.Create(CultureInfo.InvariantCulture, $"{parent.Instance.ImageName} [{parent.Instance.Pid}] — связь не проверена: без прав администратора время запуска недоступно, и нельзя исключить, что PID родителя выдан заново")
            : string.Create(CultureInfo.InvariantCulture, $"{parent.Instance.ImageName} [{parent.Instance.Pid}]")
        : Node.Instance.ParentPid is { } pid
            ? string.Create(CultureInfo.InvariantCulture, $"неизвестен: процесс с PID {pid} уже завершился или PID занят другим процессом")
            : "нет (процесс ядра)";

    /// <summary>Пометка у корня: родитель неизвестен.</summary>
    public bool ParentUnknown => Node.Parent is null && Node.Instance.ParentPid is not null;

    public int DescendantCount => Children.Sum(c => 1 + c.DescendantCount);

    public string Descendants => DescendantCount == 0 ? "нет" : Format.Plural(DescendantCount, "процесс", "процесса", "процессов");

    public string Key => Node.Key.ToString();

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool Matches(string query) =>
        Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || PidText == query
        || (HasPath && Path.Contains(query, StringComparison.OrdinalIgnoreCase));
}
