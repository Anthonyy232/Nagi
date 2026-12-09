namespace Nagi.Presentation.Common;

public interface IIncrementalItemSource
{
    bool HasMoreItems { get; }

    Task<int> LoadMoreItemsAsync();
}
