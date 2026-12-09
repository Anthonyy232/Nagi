using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Nagi.Presentation.Lists;

public interface IPagedListViewModel : INotifyPropertyChanged
{
    int CurrentPage { get; }
    int TotalPages { get; }
    PageSizeSelection PageSize { get; }
    bool CanPaginate { get; }
    IAsyncRelayCommand NextPageCommand { get; }
    IAsyncRelayCommand PreviousPageCommand { get; }
}
