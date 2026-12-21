using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SystemPulsePro.Core.Diagnostics;

namespace SystemPulsePro.Worker;

internal static class WorkerIpc
{
    private static readonly object WriteLock = new();
    private static long _lastLivenessTicks = DateTime.UtcNow.Ticks;

    public static void TouchLiveness() => Interlocked.Exchange(ref _lastLivenessTicks, DateTime.UtcNow.Ticks);

    public static bool IsRecentlyAlive(TimeSpan maxAge) =>
        (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastLivenessTicks)) <= maxAge.Ticks;

    public static void Emit(DiagnosticWorkerEvent ev)
    {
        var json = JsonSerializer.Serialize(ev);
        lock (WriteLock)
        {
            try
            {
                Console.Out.WriteLine(json);
                Console.Out.Flush();
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    public static void EmitHeartbeat()
    {
        // Only emit heartbeat when the engine has reported progress/liveness recently (AUD-008)
        if (IsRecentlyAlive(TimeSpan.FromSeconds(10)))
            Emit(new DiagnosticWorkerEvent { EventType = "Heartbeat" });
    }

    public static void EmitProgress(DiagnosticProgressUpdate progress)
    {
        TouchLiveness();
        Emit(new DiagnosticWorkerEvent { EventType = "Progress", Progress = progress });
    }

    public static void EmitCompleted(DiagnosticRunRecord result) =>
        Emit(new DiagnosticWorkerEvent { EventType = "Completed", Result = result });

    public static void EmitError(string message, bool deviceLost = false) =>
        Emit(new DiagnosticWorkerEvent { EventType = "Error", ErrorMessage = message, DeviceLost = deviceLost });
}

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                Console.Error.WriteLine($"[Worker Fatal UnhandledException] IsTerminating={e.IsTerminating}: {e.ExceptionObject}");
                Console.Error.Flush();
            }
            catch { }
        };

        Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        string? line;
        try
        {
            line = (await Console.In.ReadLineAsync())?.TrimStart('\uFEFF').Trim();
        }
        catch (Exception ex)
        {
            WorkerIpc.EmitError($"Failed to read worker command: {ex.Message}");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(line))
        {
            WorkerIpc.EmitError("Empty worker command.");
            return 1;
        }

        DiagnosticWorkerCommand? command;
        try
        {
            command = JsonSerializer.Deserialize<DiagnosticWorkerCommand>(line);
        }
        catch (Exception ex)
        {
            WorkerIpc.EmitError($"Invalid worker command JSON: {ex.Message}");
            return 1;
        }

        if (command is null)
        {
            WorkerIpc.EmitError("Null worker command.");
            return 1;
        }

        using var cts = new CancellationTokenSource();

        // Listen for parent STOP command asynchronously
        _ = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var ctrl = await Console.In.ReadLineAsync();
                    if (ctrl is null)
                    {
                        // Stdin EOF: if parent process is gone, cancel immediately to prevent orphan workers (AUD-008)
                        if (command.ParentProcessId > 0)
                        {
                            try
                            {
                                using var p = Process.GetProcessById(command.ParentProcessId);
                                if (p.HasExited) cts.Cancel();
                            }
                            catch (ArgumentException)
                            {
                                cts.Cancel();
                            }
                            catch { }
                        }
                        break;
                    }
                    if (ctrl.Trim().Equals("STOP", StringComparison.OrdinalIgnoreCase))
                    {
                        cts.Cancel();
                        break;
                    }
                }
            }
            catch
            {
                cts.Cancel();
            }
        });

        // Monitor parent process liveness as secondary watchdog (primary is Win32 JobObject KILL_ON_JOB_CLOSE)
        if (command.ParentProcessId > 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var parent = Process.GetProcessById(command.ParentProcessId);
                    await parent.WaitForExitAsync(cts.Token);
                    cts.Cancel();
                }
                catch (ArgumentException)
                {
                    // Parent process already exited before WaitForExitAsync attached (AUD-008)
                    cts.Cancel();
                }
                catch
                {
                    // Parent inaccessible
                }
            });
        }

        // Periodic heartbeat emitter so SafetySupervisor watchdog knows worker is alive
        using var heartbeatTimer = new Timer(_ => WorkerIpc.EmitHeartbeat(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));

        try
        {
            int code = await WorkerCommandRouter.DispatchAsync(command, cts.Token);
            heartbeatTimer.Change(Timeout.Infinite, Timeout.Infinite);
            try { Console.Out.Flush(); } catch { }
            return code;
        }
        catch (OperationCanceledException)
        {
            heartbeatTimer.Change(Timeout.Infinite, Timeout.Infinite);
            return 0;
        }
        catch (Exception ex)
        {
            heartbeatTimer.Change(Timeout.Infinite, Timeout.Infinite);
            WorkerIpc.EmitError($"Unhandled worker exception: {ex.Message} | {ex.StackTrace}");
            try { Console.Error.WriteLine(ex.ToString()); Console.Error.Flush(); } catch { }
            return 2;
        }
    }
}

internal static partial class WorkerCommandRouter
{
    public static Task<int> DispatchAsync(DiagnosticWorkerCommand command, CancellationToken ct)
    {
        return ExecuteRoutedCommandAsync(command, ct);
    }

    static partial void EnsurePartialHook();
}
