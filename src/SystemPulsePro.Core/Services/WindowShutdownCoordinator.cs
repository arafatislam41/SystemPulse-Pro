namespace SystemPulsePro.Core.Services;

public enum ShutdownLifecycleState
{
    Idle = 0,
    Flushing = 1,
    Completed = 2
}

/// <summary>
/// Thread-safe, idempotent asynchronous shutdown coordinator for WPF windows.
/// Eliminates UI-thread sync-over-async deadlocks during Window.Closing by cancelling
/// the initial close, flushing state asynchronously with a bounded timeout, and
/// re-invoking Window.Close() once persistence finishes (or times out safely).
/// </summary>
public sealed class WindowShutdownCoordinator
{
    private int _state = (int)ShutdownLifecycleState.Idle;
    private int _flushInvocationCount;
    private Task? _inFlightTask;

    public TimeSpan FlushTimeout { get; }
    public ShutdownLifecycleState State => (ShutdownLifecycleState)Volatile.Read(ref _state);
    public bool HasCompleted => State == ShutdownLifecycleState.Completed;
    public bool TimedOut { get; private set; }
    public Exception? LastError { get; private set; }
    public int FlushInvocationCount => Volatile.Read(ref _flushInvocationCount);
    public Task ActiveShutdownTask => _inFlightTask ?? Task.CompletedTask;

    public WindowShutdownCoordinator(TimeSpan? flushTimeout = null)
    {
        FlushTimeout = flushTimeout.HasValue && flushTimeout.Value > TimeSpan.Zero
            ? flushTimeout.Value
            : TimeSpan.FromSeconds(2.5);
    }

    /// <summary>
    /// Called synchronously from Window.Closing.
    /// Returns true if the caller MUST set e.Cancel = true while async flush completes;
    /// returns false if shutdown has already completed and the window may close immediately.
    /// </summary>
    public bool TryBeginWindowClose(
        Func<CancellationToken, Task> flushAsync,
        Action completeCloseOnUi,
        Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(flushAsync);
        ArgumentNullException.ThrowIfNull(completeCloseOnUi);

        var current = (ShutdownLifecycleState)Volatile.Read(ref _state);
        if (current == ShutdownLifecycleState.Completed)
            return false;

        if (current == ShutdownLifecycleState.Flushing)
            return true;

        if (Interlocked.CompareExchange(
                ref _state,
                (int)ShutdownLifecycleState.Flushing,
                (int)ShutdownLifecycleState.Idle) != (int)ShutdownLifecycleState.Idle)
        {
            return (ShutdownLifecycleState)Volatile.Read(ref _state) != ShutdownLifecycleState.Completed;
        }

        _inFlightTask = ExecuteFlushAndCompleteAsync(flushAsync, completeCloseOnUi, onError);
        return true;
    }

    /// <summary>
    /// Programmatic async flush entry point (e.g., automated CLI shutdown or update-triggered exit).
    /// Shares the same atomic state machine so subsequent Window.Closing never runs a duplicate flush.
    /// </summary>
    public async Task FlushOnceAsync(
        Func<CancellationToken, Task> flushAsync,
        CancellationToken cancellationToken = default,
        Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(flushAsync);

        if (Interlocked.CompareExchange(
                ref _state,
                (int)ShutdownLifecycleState.Flushing,
                (int)ShutdownLifecycleState.Idle) != (int)ShutdownLifecycleState.Idle)
        {
            var existing = _inFlightTask;
            if (existing is not null)
                await existing.ConfigureAwait(false);
            return;
        }

        var task = ExecuteFlushCoreAsync(flushAsync, cancellationToken, onError);
        _inFlightTask = task;
        await task.ConfigureAwait(false);
    }

    private async Task ExecuteFlushAndCompleteAsync(
        Func<CancellationToken, Task> flushAsync,
        Action completeCloseOnUi,
        Action<Exception>? onError)
    {
        try
        {
            await ExecuteFlushCoreAsync(flushAsync, CancellationToken.None, onError).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                completeCloseOnUi();
            }
            catch (Exception ex)
            {
                LastError ??= ex;
                try { onError?.Invoke(ex); } catch { }
            }
        }
    }

    private async Task ExecuteFlushCoreAsync(
        Func<CancellationToken, Task> flushAsync,
        CancellationToken externalToken,
        Action<Exception>? onError)
    {
        using var timeoutCts = new CancellationTokenSource(FlushTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, externalToken);

        try
        {
            Interlocked.Increment(ref _flushInvocationCount);
            await flushAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException oce)
        {
            if (timeoutCts.IsCancellationRequested && !externalToken.IsCancellationRequested)
                TimedOut = true;
            LastError = oce;
            try { onError?.Invoke(oce); } catch { }
        }
        catch (Exception ex)
        {
            LastError = ex;
            try { onError?.Invoke(ex); } catch { }
        }
        finally
        {
            Volatile.Write(ref _state, (int)ShutdownLifecycleState.Completed);
        }
    }
}
