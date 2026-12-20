using System.Threading;

namespace SystemPulsePro.App.Services;

/// <summary>
/// Cross-process named EventWaitHandle signaling so launching a second instance of SystemPulse Pro
/// immediately restores and activates the existing running instance (even when hidden in the system tray).
/// </summary>
public sealed class SingleInstanceActivationService : IDisposable
{
    public const string DefaultEventName = @"Local\SystemPulsePro_ActivateInstance_v1";

    private readonly string _eventName;
    private EventWaitHandle? _activationEvent;
    private CancellationTokenSource? _cts;
    private Thread? _listenerThread;
    private bool _disposed;

    public SingleInstanceActivationService(string eventName = DefaultEventName)
    {
        _eventName = eventName;
    }

    public static bool SignalExistingInstance(string eventName = DefaultEventName)
    {
        try
        {
            using var existing = EventWaitHandle.OpenExisting(eventName);
            return existing.Set();
        }
        catch
        {
            return false;
        }
    }

    public void StartListening(Action onActivateRequested)
    {
        ArgumentNullException.ThrowIfNull(onActivateRequested);
        if (_disposed || _listenerThread is not null) return;

        try
        {
            _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, _eventName);
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            _listenerThread = new Thread(() =>
            {
                var handles = new WaitHandle[] { _activationEvent, token.WaitHandle };
                while (!token.IsCancellationRequested)
                {
                    int idx;
                    try { idx = WaitHandle.WaitAny(handles); }
                    catch { break; }

                    if (idx == 0 && !token.IsCancellationRequested)
                    {
                        try { onActivateRequested(); } catch { }
                    }
                    else
                    {
                        break;
                    }
                }
            })
            {
                IsBackground = true,
                Name = "SystemPulsePro.SingleInstanceListener"
            };
            _listenerThread.Start();
        }
        catch
        {
            // Non-fatal: app continues normally even if named event creation is restricted
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { }
        try { _listenerThread?.Join(500); } catch { }
        try { _activationEvent?.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _activationEvent = null;
        _cts = null;
        _listenerThread = null;
    }
}
