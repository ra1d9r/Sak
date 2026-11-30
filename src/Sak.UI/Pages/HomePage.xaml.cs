namespace Sak.UI.Pages;

public partial class HomePage
{
    public HomePage(ViewModels.HomeViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
