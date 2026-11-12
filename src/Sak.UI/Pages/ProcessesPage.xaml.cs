using System.Windows;
using Sak.UI.ViewModels;

namespace Sak.UI.Pages;

public partial class ProcessesPage
{
    private readonly ProcessesViewModel _viewModel;

    public ProcessesPage(ProcessesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;

        // Снимок делается при каждом открытии раздела: процессы меняются постоянно.
        Loaded += async (_, _) => await viewModel.RefreshAsync().ConfigureAwait(true);
    }

    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        _viewModel.Selected = e.NewValue as ProcessNodeViewModel;
}
