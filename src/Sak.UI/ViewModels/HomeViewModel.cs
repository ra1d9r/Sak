using System.Globalization;
using Sak.Core.Catalog;
using Sak.Core.Ipc;
using Sak.UI.Infrastructure;
using Sak.UI.Services;

namespace Sak.UI.ViewModels;

/// <summary>Главный экран (UI-01): приложения, наблюдение, активные сессии, хранилище.</summary>
public sealed class HomeViewModel : ObservableObject
{
    private string _appsCount = "…";
    private string _appsDetails = "Каталог загружается.";
    private string _observationState = "…";
    private string _observationDetails = "Состояние службы запрашивается.";
    private string _sessionsState = "…";
    private string _sessionsDetails = string.Empty;
    private string _storageState = "…";
    private string _storageDetails = string.Empty;
    private string _historyState = "…";
    private string _historyDetails = string.Empty;
    private readonly ServiceMonitor _service;
    private readonly CatalogService _catalog;
    private bool _loadingPeriods;

    public HomeViewModel(CatalogService catalog, ServiceMonitor service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _catalog = catalog;
        catalog.Updated += (_, scan) => ShowCatalog(scan);
        if (catalog.Last is { } last)
        {
            ShowCatalog(last);
        }

        service.Changed += (_, _) => ShowService(service);
        ShowService(service);
    }

    public string AppsCount
    {
        get => _appsCount;
        private set => SetProperty(ref _appsCount, value);
    }

    public string AppsDetails
    {
        get => _appsDetails;
        private set => SetProperty(ref _appsDetails, value);
    }

    public string ObservationState
    {
        get => _observationState;
        private set => SetProperty(ref _observationState, value);
    }

    public string ObservationDetails
    {
        get => _observationDetails;
        private set => SetProperty(ref _observationDetails, value);
    }

    public string SessionsState
    {
        get => _sessionsState;
        private set => SetProperty(ref _sessionsState, value);
    }

    public string SessionsDetails
    {
        get => _sessionsDetails;
        private set => SetProperty(ref _sessionsDetails, value);
    }

    public string StorageState
    {
        get => _storageState;
        private set => SetProperty(ref _storageState, value);
    }

    public string StorageDetails
    {
        get => _storageDetails;
        private set => SetProperty(ref _storageDetails, value);
    }

    /// <summary>Сколько за сутки шло наблюдение (FS-05).</summary>
    public string HistoryState
    {
        get => _historyState;
        private set => SetProperty(ref _historyState, value);
    }

    public string HistoryDetails
    {
        get => _historyDetails;
        private set => SetProperty(ref _historyDetails, value);
    }

    /// <summary>
    /// Сводка периодов наблюдения за сутки: сколько времени шёл сбор и что вне периодов
    /// история неполная (FS-05).
    /// </summary>
    internal static (string State, string Details) History(IReadOnlyList<PeriodInfo> periods, DateTime nowUtc)
    {
        var from = nowUtc.AddDays(-1);
        var covered = TimeSpan.Zero;
        long lost = 0;
        foreach (var p in periods)
        {
            var start = p.StartedUtc < from ? from : p.StartedUtc;
            var end = p.EndedUtc ?? nowUtc;
            if (end > start)
            {
                covered += end - start;
            }

            lost += p.EventsLost;
        }

        var share = covered.TotalHours / 24 * 100;
        var state = covered.TotalMinutes < 1 ? "0 %" : string.Create(CultureInfo.CurrentCulture, $"{share:0.#} %");
        var last = periods.Count == 0
            ? "За сутки наблюдения не было."
            : string.Create(CultureInfo.CurrentCulture, $"{Format.Plural(periods.Count, "период", "периода", "периодов")} за сутки, сбор шёл {covered:hh\\:mm}, потеряно событий ETW: {lost}.");
        return (state, $"{last} Вне периодов наблюдения история неполная.");
    }
    internal static (string State, string Details) Observation(ServiceStatus? status, bool installed)
    {
        if (status is null)
        {
            return installed
                ? ("Служба остановлена", "Служба Sak установлена, но не отвечает. Наблюдение не идёт: история за это время неполная.")
                : ("Нет службы", "Служба Sak не установлена: наблюдение и сессии недоступны. Установка — в «Настройках».");
        }

        var mode = status.Mode == MonitoringMode.Continuous ? "постоянное наблюдение" : "только сессии";
        if (status.Paused)
        {
            return ("Пауза", $"Режим: {mode}. События не собираются; записанное доступно.");
        }

        return status.Collecting
            ? ("Идёт", string.Create(CultureInfo.CurrentCulture, $"Режим: {mode}. Сбор с {status.CollectingSinceUtc?.ToLocalTime():t}, потеряно событий ETW: {status.EventsLost}."))
            : ("Ожидание", $"Режим: {mode}. Сбор начнётся вместе с сессией; без сессий события не записываются.");
    }

    private void ShowService(ServiceMonitor service)
    {
        var status = service.Status;
        (ObservationState, ObservationDetails) = Observation(status, service.Installed);
        _ = LoadPeriodsAsync(status is not null);
        if (_catalog.Last is { } scan)
        {
            ShowCatalog(scan);
        }

        if (status is null)
        {
            SessionsState = "—";
            SessionsDetails = "Сессии записывает служба.";
            StorageState = "—";
            StorageDetails = "База наблюдений доступна через службу.";
            return;
        }

        SessionsState = status.ActiveSessions.ToString(CultureInfo.CurrentCulture);
        SessionsDetails = status.ActiveSessions == 0
            ? "Новая сессия — в разделе «Сессии» или «sak run -- <команда>»."
            : "Программы под наблюдением; подробности — в разделе «Сессии».";
        StorageState = Format.Size(status.DatabaseBytes);
        StorageDetails = string.Create(CultureInfo.CurrentCulture, $"База {status.DatabasePath}; с запуска службы записано событий: {status.EventsWritten}.");
    }

    private async Task LoadPeriodsAsync(bool available)
    {
        if (!available)
        {
            HistoryState = "—";
            HistoryDetails = "Периоды наблюдения хранит служба. Без неё история событий не ведётся.";
            return;
        }

        if (_loadingPeriods)
        {
            return;
        }

        _loadingPeriods = true;
        try
        {
            var now = DateTime.UtcNow;
            var periods = (await _service.Client.SendAsync("periods.list", new PeriodsArgs(now.AddDays(-1))).ConfigureAwait(true)).Read<List<PeriodInfo>>();
            (HistoryState, HistoryDetails) = History(periods, now);
        }
        catch (Exception e) when (e is ServiceUnavailableException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            HistoryState = "—";
        }
        finally
        {
            _loadingPeriods = false;
        }
    }

    private void ShowCatalog(CatalogScan scan)
    {
        AppsCount = scan.Apps.Count.ToString(CultureInfo.CurrentCulture);
        var store = scan.CountBy(AppSource.Msix);
        AppsDetails = $"{Format.Plural(scan.Apps.Count - store, "программа", "программы", "программ")} и {store} из Microsoft Store."
            + (_catalog.LastUpdate is { } update ? " " + Changes(update) : string.Empty);
    }

    internal static string Changes(CatalogUpdate u)
    {
        if (u.FirstScan)
        {
            return "Каталог сохранён: дальше Sak отмечает новые и исчезнувшие приложения.";
        }

        var parts = new List<string>();
        if (u.Added > 0)
        {
            parts.Add($"новых {u.Added} ({string.Join(", ", u.AddedNames.Take(3))})");
        }

        if (u.Disappeared > 0)
        {
            parts.Add($"исчезло {u.Disappeared} ({string.Join(", ", u.DisappearedNames.Take(3))})");
        }

        if (u.VersionChanged > 0)
        {
            parts.Add($"обновлено {u.VersionChanged}");
        }

        if (u.PathMissing > 0)
        {
            parts.Add($"без папки установки {u.PathMissing}");
        }

        return parts.Count == 0 ? "С прошлого сканирования изменений нет." : "С прошлого сканирования: " + string.Join("; ", parts) + ".";
    }
}
