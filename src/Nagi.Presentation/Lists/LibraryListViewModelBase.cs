using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Platform;
using Nagi.Presentation.Common;

namespace Nagi.Presentation.Lists;

public abstract partial class LibraryListViewModelBase : SearchableViewModelBase
{
    protected readonly ILibraryNotifier _libraryNotifier;
    private readonly Debouncer _libraryChangeDebouncer;
    private CancellationTokenSource? _loadCts;
    protected bool _isDisposed;
    protected bool _hasLoaded;

    protected LibraryListViewModelBase(ILibraryNotifier libraryNotifier, IDispatcherService dispatcherService,
        ILogger logger, TimeProvider? timeProvider) : base(dispatcherService, logger)
    {
        _libraryNotifier = libraryNotifier;
        _libraryChangeDebouncer = new Debouncer(TimeSpan.FromSeconds(1), timeProvider);
        _libraryNotifier.Changed += OnLibraryChanged;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial bool HasLoadError { get; set; }

    public bool ShowEmptyState => _hasLoaded && !IsLoading && !HasLoadError && IsListEmpty;

    protected abstract bool IsListEmpty { get; }

    public abstract Task LoadAsync(CancellationToken cancellationToken);

    protected virtual bool ShouldReloadOnLibraryChange(LibraryChange change) => change.AffectsSongs;

    protected virtual void OnLoadingChanged() { }

    partial void OnIsLoadingChanged(bool value) => OnLoadingChanged();

    private void OnLibraryChanged(object? sender, LibraryChange change)
    {
        if (!ShouldReloadOnLibraryChange(change)) return;

        _libraryChangeDebouncer.Trigger(token => _dispatcherService.EnqueueAsync(() =>
            token.IsCancellationRequested ? Task.CompletedTask : LoadAsync(token)));
    }

    protected CancellationToken BeginLoad(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = source.Token;
        ReplaceLoad(source);
        return token;
    }

    protected void CancelLoad() => ReplaceLoad(null);

    private void ReplaceLoad(CancellationTokenSource? source)
    {
        var previous = Interlocked.Exchange(ref _loadCts, source);
        previous?.Cancel();
        previous?.Dispose();
    }

    public override void ResetState()
    {
        base.ResetState();
        _libraryChangeDebouncer.Cancel();
        CancelLoad();
    }

    public override void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _libraryNotifier.Changed -= OnLibraryChanged;
        _libraryChangeDebouncer.Dispose();
        CancelLoad();
        base.Dispose();
    }
}
