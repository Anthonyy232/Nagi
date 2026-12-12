using System.Diagnostics.CodeAnalysis;
using System.Collections;
using System.Collections.Specialized;
using Microsoft.UI.Xaml.Data;
using Nagi.Presentation.Common;
using Windows.Foundation;

namespace Nagi.WinUI.Helpers;

[SuppressMessage("Design", "CA1010", Justification = "WinUI binds to the non-generic IList.")]
public sealed partial class IncrementalLoadingAdapter : IList, INotifyCollectionChanged, ISupportIncrementalLoading
{
    private readonly IList _items;
    private readonly IIncrementalItemSource _source;

    public IncrementalLoadingAdapter(IIncrementalItemSource source)
    {
        _items = (IList)source;
        _source = source;
    }

    private NotifyCollectionChangedEventHandler? _collectionChanged;

    public event NotifyCollectionChangedEventHandler? CollectionChanged
    {
        add
        {
            if (_collectionChanged is null && value is not null)
                ((INotifyCollectionChanged)_source).CollectionChanged += OnCollectionChanged;
            _collectionChanged += value;
        }
        remove
        {
            _collectionChanged -= value;
            if (_collectionChanged is null)
                ((INotifyCollectionChanged)_source).CollectionChanged -= OnCollectionChanged;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        _collectionChanged?.Invoke(this, e);

    public bool HasMoreItems => _source.HasMoreItems;

    public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count) => LoadAsync().AsAsyncOperation();

    private async Task<LoadMoreItemsResult> LoadAsync() =>
        new() { Count = (uint)await _source.LoadMoreItemsAsync() };

    public object? this[int index] { get => _items[index]; set => _items[index] = value; }
    public bool IsFixedSize => _items.IsFixedSize;
    public bool IsReadOnly => _items.IsReadOnly;
    public int Count => _items.Count;
    public bool IsSynchronized => _items.IsSynchronized;
    public object SyncRoot => _items.SyncRoot;
    public int Add(object? value) => _items.Add(value);
    public void Clear() => _items.Clear();
    public bool Contains(object? value) => _items.Contains(value);
    public int IndexOf(object? value) => _items.IndexOf(value);
    public void Insert(int index, object? value) => _items.Insert(index, value);
    public void Remove(object? value) => _items.Remove(value);
    public void RemoveAt(int index) => _items.RemoveAt(index);
    public void CopyTo(Array array, int index) => _items.CopyTo(array, index);
    public IEnumerator GetEnumerator() => _items.GetEnumerator();
}
