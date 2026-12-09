using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SystemPulsePro.Core.Diagnostics;

namespace SystemPulsePro.Worker;

internal static class WorkerIpc
{
    private static readonly object WriteLock = new();

    public static void Emit(DiagnosticWorkerEvent ev)
    {
        var json = JsonSerializer.Serialize(ev);
        lock (WriteLock)
        {
            Console.Out.WriteLine(json);
            Console.Out.Flush();
        }
    }

    public static void EmitHeartbeat() => Emit(new DiagnosticWorkerEvent { EventType = "Heartbeat" });

    public static void EmitProgress(DiagnosticProgressUpdate progress) =>
        Emit(new DiagnosticWorkerEvent { EventType = "Progress", Progress = progress });

    public static void EmitCompleted(DiagnosticRunRecord result) =>
        Emit(new DiagnosticWorkerEvent { EventType = "Completed", Result = result });

    public static void EmitError(string message, bool deviceLost = false) =>
        Emit(new DiagnosticWorkerEvent { EventType = "Error", ErrorMessage = message, DeviceLost = deviceLost });
}

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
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
                        // Stdin closed by caller after dispatching single command; keep running until completed, STOP, or parent exit.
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
                catch
                {
                    // Parent exited or inaccessible
                }
            });
        }

        // Periodic heartbeat emitter so SafetySupervisor watchdog knows worker is alive
        using var heartbeatTimer = new Timer(_ => WorkerIpc.EmitHeartbeat(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));

        try
        {
            return await WorkerCommandRouter.DispatchAsync(command, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            WorkerIpc.EmitError($"Unhandled worker exception: {ex.Message} | {ex.StackTrace}");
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
