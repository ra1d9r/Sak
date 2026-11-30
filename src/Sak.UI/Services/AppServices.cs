namespace Sak.UI.Services;

/// <summary>Общие службы окна: создаются один раз при запуске и передаются страницам.</summary>
public sealed class AppServices
{
    private AppServices(UiSettingsStore settingsStore, ThemeService theme, CatalogService catalog, ServiceMonitor service)
    {
        Service = service;
        SettingsStore = settingsStore;
        Theme = theme;
        Catalog = catalog;
    }

    public UiSettingsStore SettingsStore { get; }

    public ThemeService Theme { get; }

    public CatalogService Catalog { get; }

    public ServiceMonitor Service { get; }

    public static AppServices Create() => Create(new ServiceMonitor());

    private static AppServices Create(ServiceMonitor service) =>
        new(UiSettingsStore.Default, new ThemeService(), new CatalogService(service.Client), service);
}
