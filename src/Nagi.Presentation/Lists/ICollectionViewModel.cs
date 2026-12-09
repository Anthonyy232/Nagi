using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Nagi.Presentation.Lists;

public interface ICollectionViewModel : INotifyPropertyChanged
{
    string SearchTerm { get; set; }

    ISortOrderSelection? Sort { get; }

    IAsyncRelayCommand PlayRandomCommand { get; }

    Task LoadAsync(CancellationToken cancellationToken);

    void ResetState();

    void Open(object item);
}
