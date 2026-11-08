namespace Xxsm.Desktop.ViewModels;

/// <summary>A view model that knows when it is on screen, and cleans up when it is not.</summary>
/// <remarks>What <see cref="OnActivated"/> subscribes, <see cref="OnDeactivated"/> undoes; deactivating twice is
/// safe.</remarks>
public abstract partial class ViewModelBase : ObservableState, IDisposable
{
    private readonly List<Task> _pending = [];
    private readonly Lock _gate = new();

    private CancellationTokenSource? _activation;
    private bool _disposed;

    /// <summary>Whether the view model is currently on screen.</summary>
    [ObservableProperty]
    private bool _isActive;

    /// <summary>Whether something long-running is in flight.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>What that something is, for the progress indicator.</summary>
    [ObservableProperty]
    private string? _busyMessage;

    /// <summary>Cancelled when the view model leaves the screen; every async operation it starts honours it.</summary>
    protected CancellationToken ActivationToken =>
        _activation?.Token ?? new CancellationToken(canceled: true);

    /// <summary>Puts the view model on screen.</summary>
    public void Activate()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsActive)
        {
            return;
        }

        _activation = new CancellationTokenSource();
        IsActive = true;

        OnActivated();
    }

    /// <summary>Takes the view model off screen and undoes everything activation did.</summary>
    public void Deactivate()
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;

        // Cancelled before OnDeactivated, so an awaiting handler sees the cancellation first.
        _activation?.Cancel();

        try
        {
            OnDeactivated();
        }
        finally
        {
            _activation?.Dispose();
            _activation = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases what the view model holds.</summary>
    /// <param name="disposing">True when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed || !disposing)
        {
            return;
        }

        Deactivate();
        _disposed = true;
    }

    /// <summary>Completes when everything started so far has finished; later work is not waited for.</summary>
    public Task WhenIdleAsync()
    {
        Task[] outstanding;

        lock (_gate)
        {
            outstanding = [.. _pending];
        }

        return Task.WhenAll(outstanding);
    }

    /// <summary>Records fire-and-forget work so <see cref="WhenIdleAsync"/> can await it.</summary>
    /// <param name="work">The task that was started.</param>
    protected void Track(Task work)
    {
        ArgumentNullException.ThrowIfNull(work);

        lock (_gate)
        {
            _pending.RemoveAll(task => task.IsCompleted);
            _pending.Add(work);
        }
    }

    /// <summary>Called when the view model comes on screen.</summary>
    protected virtual void OnActivated()
    {
    }

    /// <summary>Called when it leaves. Unsubscribe here, and dispose anything holding an OS resource.</summary>
    protected virtual void OnDeactivated()
    {
    }
}
