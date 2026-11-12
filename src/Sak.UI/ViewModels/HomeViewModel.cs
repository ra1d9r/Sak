using Sak.Core.Catalog;
using Sak.UI.Infrastructure;
using Sak.UI.Services;

namespace Sak.UI.ViewModels;

/// <summary>Главный экран (UI-01): приложения, процессы, наблюдение, сессии, хранилище.</summary>
public sealed class HomeViewModel : ObservableObject
{
    private string _appsCount = "…";
    private string _appsDetails = "Каталог загружается.";

    public HomeViewModel(CatalogService catalog)
    {
        catalog.Updated += (_, scan) => ShowCatalog(scan);
        if (catalog.Last is { } last)
        {
            ShowCatalog(last);
        }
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

    /// <summary>
    /// Наблюдение в окне пока не подключено: служба Sak — следующие недели. Экран говорит
    /// об этом прямо, а не показывает пустую историю как полную (UI-06, FS-05).
    /// </summary>
    public string ObservationState { get; } = "Выключено";

    public string ObservationDetails { get; } = "Служба Sak ещё не подключена к окну. Живой поток событий: «sak probe» в терминале от имени администратора.";

    public string SessionsState { get; } = "Нет";

    public string SessionsDetails { get; } = "Записанных сессий пока нет. Запуск программы под наблюдением: «sak probe --run <команда>».";

    public string StorageState { get; } = "Не создано";

    public string StorageDetails { get; } = "История событий пока не сохраняется: база данных появится вместе со службой.";

    private void ShowCatalog(CatalogScan scan)
    {
        AppsCount = scan.Apps.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        var store = scan.CountBy(AppSource.Msix);
        AppsDetails = $"{Format.Plural(scan.Apps.Count - store, "программа", "программы", "программ")} и {store} из Microsoft Store.";
    }
}
