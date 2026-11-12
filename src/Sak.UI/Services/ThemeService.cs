using System.Windows;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Sak.UI.Services;

/// <summary>Применяет тему оформления (UI-04): системную с отслеживанием её смены, светлую или тёмную.</summary>
public sealed class ThemeService
{
    private const WindowBackdropType Backdrop = WindowBackdropType.Mica;

    private Window? _window;

    public ThemeChoice Current { get; private set; } = ThemeChoice.System;

    public void Attach(Window window) => _window = window;

    public void Apply(ThemeChoice mode)
    {
        Current = mode;
        if (_window is not null)
        {
            if (mode == ThemeChoice.System)
            {
                SystemThemeWatcher.Watch(_window, Backdrop, true);
            }
            else
            {
                SystemThemeWatcher.UnWatch(_window);
            }
        }

        ApplicationThemeManager.Apply(Resolve(mode), Backdrop, true);
    }

    private static ApplicationTheme Resolve(ThemeChoice mode) => mode switch
    {
        ThemeChoice.Light => ApplicationTheme.Light,
        ThemeChoice.Dark => ApplicationTheme.Dark,
        _ => ApplicationThemeManager.GetSystemTheme() switch
        {
            SystemTheme.Dark or SystemTheme.HCBlack or SystemTheme.HC1 or SystemTheme.HC2 or SystemTheme.Glow or SystemTheme.CapturedMotion => ApplicationTheme.Dark,
            _ => ApplicationTheme.Light,
        },
    };
}
