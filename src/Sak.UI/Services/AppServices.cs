namespace Sak.UI.Services;

/// <summary>Общие службы окна: создаются один раз при запуске и передаются страницам.</summary>
public sealed class AppServices
{
    private AppServices(UiSettingsStore settingsStore, ThemeService theme)
    {
        SettingsStore = settingsStore;
        Theme = theme;
    }

    public UiSettingsStore SettingsStore { get; }

    public ThemeService Theme { get; }

    public static AppServices Create() => new(UiSettingsStore.Default, new ThemeService());
}
