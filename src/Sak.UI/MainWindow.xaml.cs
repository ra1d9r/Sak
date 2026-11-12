using System.Windows;
using Sak.UI.Infrastructure;
using Sak.UI.Pages;
using Sak.UI.Services;
using Sak.UI.ViewModels;

namespace Sak.UI;

/// <summary>Главное окно: навигация по разделам «Главная», «Приложения», «Процессы», «Сессии», «Настройки».</summary>
public partial class MainWindow
{
    public MainWindow(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        InitializeComponent();

        services.Theme.Attach(this);
        services.Theme.Apply(services.SettingsStore.Load().Theme);

        var pages = new PageProvider()
            .Register(() => new HomePage(new HomeViewModel()))
            .Register(() => new AppsPage())
            .Register(() => new ProcessesPage())
            .Register(() => new SessionsPage())
            .Register(() => new SettingsPage(new SettingsViewModel(services.Theme, services.SettingsStore)));
        Navigation.SetPageProviderService(pages);

        Loaded += (_, _) => Navigation.Navigate(typeof(HomePage));
    }
}
