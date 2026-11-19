using Sak.UI.ViewModels;

namespace Sak.UI.Pages;

public partial class SessionsPage
{
    public SessionsPage(SessionsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;

        // Список обновляется, только пока страница видна.
        Loaded += (_, _) => viewModel.Activate();
        Unloaded += (_, _) => viewModel.Deactivate();
    }
}
