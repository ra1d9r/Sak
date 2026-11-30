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
            .Register(() => new HomePage(new HomeViewModel(services.Catalog, services.Service)))
            .Register(() => new AppsPage(new AppsViewModel(services.Catalog)))
            .Register(() => new ProcessesPage(new ProcessesViewModel(services.Service)))
            .Register(() => new SessionsPage(new SessionsViewModel()))
            .Register(() => new SettingsPage(new SettingsViewModel(services.Theme, services.SettingsStore, services.Service)));
        Navigation.SetPageProviderService(pages);

        var notifier = new AlertNotifier(services.Service, Snackbars);
        Loaded += (_, _) =>
        {
            notifier.Start();
            Navigation.Navigate(typeof(HomePage));

            // Каталог сканируется сразу: главная показывает число приложений.
            _ = services.Catalog.GetAsync();
        };
    }
}
