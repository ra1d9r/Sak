using Wpf.Ui.Abstractions;

namespace Sak.UI.Infrastructure;

/// <summary>
/// Создаёт страницы навигации с их зависимостями. Каждая страница создаётся один раз:
/// при возврате к разделу его состояние (поиск, выделение) сохраняется.
/// </summary>
public sealed class PageProvider : INavigationViewPageProvider
{
    private readonly Dictionary<Type, Func<object>> _factories = [];
    private readonly Dictionary<Type, object> _pages = [];

    public PageProvider Register<TPage>(Func<TPage> factory)
        where TPage : class
    {
        _factories[typeof(TPage)] = factory;
        return this;
    }

    public object? GetPage(Type pageType)
    {
        if (_pages.TryGetValue(pageType, out var page))
        {
            return page;
        }

        if (!_factories.TryGetValue(pageType, out var factory))
        {
            return null;
        }

        page = factory();
        _pages[pageType] = page;
        return page;
    }
}
