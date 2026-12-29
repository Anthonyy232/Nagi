using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics.CodeAnalysis;

namespace Nagi.Presentation.Common;

[SuppressMessage("Design", "CA1010", Justification = "WinUI binds to the non-generic IList.")]
public interface IIncrementalItemSource : IList, INotifyCollectionChanged
{
    bool HasMoreItems { get; }

    Task<int> LoadMoreItemsAsync();
}
