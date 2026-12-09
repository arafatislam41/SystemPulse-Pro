using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Worker.Engines;

namespace SystemPulsePro.Worker;

internal static partial class WorkerCommandRouter
{
    private static Task<int> ExecuteRoutedCommandAsync(DiagnosticWorkerCommand command, CancellationToken ct)
    {
        switch (command.CommandType)
        {
            case "DiscoverGpus":
                var adapters = GpuDirect3D11Engine.DiscoverAdapters();
                WorkerIpc.Emit(new DiagnosticWorkerEvent { EventType = "GpuAdapters", GpuAdapters = adapters });
                return Task.FromResult(0);

            case "CpuBenchmark":
                var cpuRes = CpuBenchmarkEngine.Run(command.CpuBenchmark ?? new CpuBenchmarkRequest(), ct);
                WorkerIpc.EmitCompleted(cpuRes);
                return Task.FromResult(0);

            case "MemoryBenchmark":
                var memRes = MemoryBenchmarkEngine.Run(command.MemoryBenchmark ?? new MemoryBenchmarkRequest(), ct);
                WorkerIpc.EmitCompleted(memRes);
                return Task.FromResult(0);

            case "GpuBenchmark":
                var gpuRes = GpuDirect3D11Engine.RunBenchmark(command.GpuBenchmark ?? new GpuBenchmarkRequest(), ct);
                WorkerIpc.EmitCompleted(gpuRes);
                return Task.FromResult(0);

            case "CpuStressTest":
                var cpuStressRes = CpuStressEngine.Run(command.CpuStress ?? new CpuStressRequest(), ct);
                WorkerIpc.EmitCompleted(cpuStressRes);
                return Task.FromResult(0);

            case "GpuStressTest":
                var gpuStressRes = GpuStressEngine.Run(command.GpuStress ?? new GpuStressRequest(), ct);
                WorkerIpc.EmitCompleted(gpuStressRes);
                return Task.FromResult(0);

            case "RamTester":
                var ramRes = RamTesterEngine.Run(command.RamTest ?? new RamTestRequest(), ct);
                WorkerIpc.EmitCompleted(ramRes);
                return Task.FromResult(0);

            case "VramTester":
                var vramRes = VramTesterEngine.Run(command.VramTest ?? new VramTestRequest(), ct);
                WorkerIpc.EmitCompleted(vramRes);
                return Task.FromResult(0);

            default:
                WorkerIpc.EmitError($"Unknown worker command '{command.CommandType}'.");
                return Task.FromResult(1);
        }
    }
}
