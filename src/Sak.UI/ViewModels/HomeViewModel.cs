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

    public HomeViewModel(CatalogService catalog, ServiceMonitor service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);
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

    private void ShowCatalog(CatalogScan scan)
    {
        AppsCount = scan.Apps.Count.ToString(CultureInfo.CurrentCulture);
        var store = scan.CountBy(AppSource.Msix);
        AppsDetails = $"{Format.Plural(scan.Apps.Count - store, "программа", "программы", "программ")} и {store} из Microsoft Store.";
    }
}
