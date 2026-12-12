using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nagi.Core.Library;

namespace Nagi.Presentation.Shell;

public partial class GlobalOperationViewModel : ObservableObject
{
    private Action? _cancel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInProgress))]
    private partial Scope? ActiveScope { get; set; }

    public bool IsInProgress => ActiveScope is not null;
    [ObservableProperty] public partial string StatusMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial double ProgressValue { get; set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool IsCancellable { get; set; }

    public IDisposable? TryBegin(string status, Action? cancel = null)
    {
        if (IsInProgress) return null;
        ActiveScope = new Scope(this);
        StatusMessage = status;
        ProgressValue = 0;
        IsIndeterminate = true;
        SetCancellation(cancel);
        return ActiveScope;
    }

    private void End()
    {
        SetCancellation(null);
        IsIndeterminate = false;
        ActiveScope = null;
    }

    private void SetCancellation(Action? cancel)
    {
        Interlocked.Exchange(ref _cancel, cancel);
        IsCancellable = cancel != null;
    }

    public IProgress<ScanProgress> CreateProgress(CancellationToken token = default)
    {
        var scope = ActiveScope;
        return new Progress<ScanProgress>(progress =>
        {
            if (scope is null || scope != ActiveScope || token.IsCancellationRequested) return;
            StatusMessage = progress.StatusText;
            IsIndeterminate = progress.IsIndeterminate || progress.Percentage < 5;
            ProgressValue = progress.Percentage;
        });
    }

    private bool CanCancel() => IsCancellable;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        var cancel = Interlocked.Exchange(ref _cancel, null);
        IsCancellable = false;
        cancel?.Invoke();
    }

    private sealed class Scope(GlobalOperationViewModel operation) : IDisposable
    {
        private GlobalOperationViewModel? _operation = operation;

        public void Dispose() => Interlocked.Exchange(ref _operation, null)?.End();
    }
}
