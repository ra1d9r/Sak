using Sak.UI.ViewModels;

namespace Sak.UI.Pages;

public partial class AppsPage
{
    public AppsPage(AppsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += async (_, _) => await viewModel.LoadAsync().ConfigureAwait(true);
    }
}
