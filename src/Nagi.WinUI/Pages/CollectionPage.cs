using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Nagi.Presentation.Lists;

namespace Nagi.WinUI.Pages;

public abstract class CollectionPage : ViewModelPage
{
    private ICollectionViewModel? _collection;

    protected void InitializeCollection(ICollectionViewModel collection, ListViewBase grid)
    {
        _collection = collection;
        grid.ItemClick += (_, e) => collection.Open(e.ClickedItem);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await _collection!.LoadAsync(CancellationToken.None);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _collection!.ResetState();
    }
}
