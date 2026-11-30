using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sak.UI.ViewModels;

namespace Sak.UI.Pages;

public partial class ProcessesPage
{
    private readonly ProcessesViewModel _viewModel;
    private double _offset;

    public ProcessesPage(ProcessesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;

        // Дерево обновляется, только пока раздел открыт.
        Loaded += (_, _) => viewModel.Activate();
        Unloaded += (_, _) => viewModel.Deactivate();

        // Перестройка дерева не сбрасывает прокрутку.
        viewModel.Rebuilding += (_, _) => _offset = Scroller()?.VerticalOffset ?? 0;
        viewModel.Rebuilt += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Scroller()?.ScrollToVerticalOffset(_offset));
    }

    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        _viewModel.Selected = e.NewValue as ProcessNodeViewModel;

    private ScrollViewer? Scroller() => Find<ScrollViewer>(Tree);

    private static T? Find<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found || Find<T>(child) is { } nested && (found = nested) is not null)
            {
                return found;
            }
        }

        return null;
    }
}
