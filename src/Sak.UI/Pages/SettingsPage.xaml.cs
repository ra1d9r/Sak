namespace Sak.UI.Pages;

public partial class SettingsPage
{
    public SettingsPage(ViewModels.SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
