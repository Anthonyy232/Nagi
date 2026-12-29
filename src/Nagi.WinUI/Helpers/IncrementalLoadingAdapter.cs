using System.Diagnostics.CodeAnalysis;
using System.Collections;
using System.Collections.Specialized;
using Microsoft.UI.Xaml.Data;
using Nagi.Presentation.Common;
using Windows.Foundation;

namespace Nagi.WinUI.Helpers;

[SuppressMessage("Design", "CA1010", Justification = "WinUI binds to the non-generic IList.")]
public sealed partial class IncrementalLoadingAdapter(IIncrementalItemSource source)
    : IList, INotifyCollectionChanged, ISupportIncrementalLoading
{
    private NotifyCollectionChangedEventHandler? _collectionChanged;

    public event NotifyCollectionChangedEventHandler? CollectionChanged
    {
        add
        {
            if (_collectionChanged is null && value is not null)
                source.CollectionChanged += OnCollectionChanged;
            _collectionChanged += value;
        }
        remove
        {
            _collectionChanged -= value;
            if (_collectionChanged is null)
                source.CollectionChanged -= OnCollectionChanged;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        _collectionChanged?.Invoke(this, e);

    public bool HasMoreItems => source.HasMoreItems;

    public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count) => LoadAsync().AsAsyncOperation();

    private async Task<LoadMoreItemsResult> LoadAsync() =>
        new() { Count = (uint)await source.LoadMoreItemsAsync() };

    public object? this[int index] { get => source[index]; set => source[index] = value; }
    public bool IsFixedSize => source.IsFixedSize;
    public bool IsReadOnly => source.IsReadOnly;
    public int Count => source.Count;
    public bool IsSynchronized => source.IsSynchronized;
    public object SyncRoot => source.SyncRoot;
    public int Add(object? value) => source.Add(value);
    public void Clear() => source.Clear();
    public bool Contains(object? value) => source.Contains(value);
    public int IndexOf(object? value) => source.IndexOf(value);
    public void Insert(int index, object? value) => source.Insert(index, value);
    public void Remove(object? value) => source.Remove(value);
    public void RemoveAt(int index) => source.RemoveAt(index);
    public void CopyTo(Array array, int index) => source.CopyTo(array, index);
    public IEnumerator GetEnumerator() => source.GetEnumerator();
}
