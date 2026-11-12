using System.Windows;
using Sak.UI.Services;

namespace Sak.UI;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var services = AppServices.Create();
        var window = new MainWindow(services);
        MainWindow = window;
        window.Show();
    }
}
