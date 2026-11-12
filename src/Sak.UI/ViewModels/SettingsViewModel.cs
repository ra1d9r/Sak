using System.Reflection;
using Sak.UI.Infrastructure;
using Sak.UI.Services;

namespace Sak.UI.ViewModels;

/// <summary>Настройки: тема оформления и сведения о программе.</summary>
public sealed class SettingsViewModel(ThemeService theme, UiSettingsStore store) : ObservableObject
{
    public bool IsSystemTheme
    {
        get => theme.Current == ThemeChoice.System;
        set => Select(value, ThemeChoice.System);
    }

    public bool IsLightTheme
    {
        get => theme.Current == ThemeChoice.Light;
        set => Select(value, ThemeChoice.Light);
    }

    public bool IsDarkTheme
    {
        get => theme.Current == ThemeChoice.Dark;
        set => Select(value, ThemeChoice.Dark);
    }

    public string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "неизвестна";

    public string SettingsPath => store.FilePath;

    private void Select(bool selected, ThemeChoice mode)
    {
        if (!selected || theme.Current == mode)
        {
            return;
        }

        theme.Apply(mode);
        store.Save(store.Load() with { Theme = mode });
        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsDarkTheme));
    }
}
