using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Worker.Engines;

/// <summary>
/// Controlled multi-threaded CPU Stability Stress Engine (MIT).
/// Supports Integer, FP64, SSE2, AVX2/FMA3, and Mixed workloads with deterministic calculation
/// verification against golden reference checksums, configurable core affinity &amp; duty-cycle intensity,
/// and strict read-only operation (never alters CPU voltage, clocks, or BIOS settings).
/// </summary>
internal static class CpuStressEngine
{
    public static DiagnosticRunRecord Run(CpuStressRequest request, CancellationToken ct)
    {
        var swTotal = Stopwatch.StartNew();
        int threads = Math.Clamp(request.ThreadCount <= 0 ? Environment.ProcessorCount : request.ThreadCount, 1, Environment.ProcessorCount);
        int durationSec = Math.Clamp(request.DurationSeconds <= 0 ? 30 : request.DurationSeconds, 5, 600);
        int intensity = Math.Clamp(request.IntensityPercent <= 0 ? 85 : request.IntensityPercent, 10, 100);

        // Dynamically resolve effective workload based on actual CPU ISA
        var effectiveWorkload = ResolveSupportedWorkload(request.Workload);

        // Compute deterministic golden reference values on 1 thread prior to stress loop
        ulong expectedInt = ComputeIntegerBlock(0x120A55AAu);
        double expectedFp = ComputeFp64Block(1.000123);
        float expectedSimd = ComputeSimdBlock(effectiveWorkload == CpuWorkloadKind.SimdSse2);

        long totalIterations = 0;
        long totalErrors = 0;
        var errorSamples = new ConcurrentBag<string>();
        var targetCoreIndices = DecodeAffinityMask(request.CoreAffinityMask, threads);

        using var ctsLocal = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tasks = new Task[threads];

        for (int t = 0; t < threads; t++)
        {
            int workerIdx = t;
            int? pinnedCore = workerIdx < targetCoreIndices.Count ? targetCoreIndices[workerIdx] : null;
            tasks[t] = Task.Factory.StartNew(() =>
            {
                if (pinnedCore.HasValue && pinnedCore.Value < 64)
                {
                    try { SetThreadAffinityMask(GetCurrentThread(), (nuint)(1UL << pinnedCore.Value)); } catch { }
                }

                long localIter = 0;
                var dutySw = Stopwatch.StartNew();
                const double targetWorkSliceMs = 25.0; // Prevents 15.6ms timer-tick duty-cycle collapse (AUD-018)

                while (swTotal.Elapsed.TotalSeconds < durationSec && !ctsLocal.IsCancellationRequested)
                {
                    dutySw.Restart();
                    do
                    {
                        bool err = false;

                        switch (effectiveWorkload)
                        {
                            case CpuWorkloadKind.Integer:
                                if (ComputeIntegerBlock(0x120A55AAu) != expectedInt) err = true;
                                break;
                            case CpuWorkloadKind.FloatingPoint:
                            {
                                double actual = ComputeFp64Block(1.000123);
                                if (double.IsNaN(actual) || double.IsInfinity(actual) || Math.Abs(actual - expectedFp) > 1e-9) err = true;
                                break;
                            }
                            case CpuWorkloadKind.SimdSse2:
                            {
                                float actual = ComputeSimdBlock(forceSse2: true);
                                if (float.IsNaN(actual) || float.IsInfinity(actual) || Math.Abs(actual - expectedSimd) > 1e-4f) err = true;
                                break;
                            }
                            case CpuWorkloadKind.SimdAvx2Fma:
                            {
                                float actual = ComputeSimdBlock(forceSse2: false);
                                if (float.IsNaN(actual) || float.IsInfinity(actual) || Math.Abs(actual - expectedSimd) > 1e-4f) err = true;
                                break;
                            }
                            default: // Mixed rotates across all deterministic kernels
                                if ((localIter % 3) == 0 && ComputeIntegerBlock(0x120A55AAu) != expectedInt) err = true;
                                else if ((localIter % 3) == 1)
                                {
                                    double actual = ComputeFp64Block(1.000123);
                                    if (double.IsNaN(actual) || double.IsInfinity(actual) || Math.Abs(actual - expectedFp) > 1e-9) err = true;
                                }
                                else if ((localIter % 3) == 2)
                                {
                                    float actual = ComputeSimdBlock(forceSse2: false);
                                    if (float.IsNaN(actual) || float.IsInfinity(actual) || Math.Abs(actual - expectedSimd) > 1e-4f) err = true;
                                }
                                break;
                        }

                        // Controlled self-test error injection hook for deterministic regression tests
                        if (request.InjectSimulatedErrorForTest && workerIdx == 0 && localIter == 2)
                        {
                            err = true;
                        }

                        localIter++;
                        Interlocked.Increment(ref totalIterations);

                        if (err)
                        {
                            long errCount = Interlocked.Increment(ref totalErrors);
                            if (errorSamples.Count < 16)
                            {
                                errorSamples.Add($"Thread #{workerIdx} (Core {pinnedCore?.ToString() ?? "Auto"}), Iter {localIter}: deterministic verification mismatch on {effectiveWorkload} workload.");
                            }
                            if (errCount >= 1)
                            {
                                WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                                    DiagnosticToolKind.CpuStressTest,
                                    Math.Min(99, swTotal.Elapsed.TotalSeconds / durationSec * 100.0),
                                    "Verification Error",
                                    $"Calculation error detected on thread #{workerIdx}!",
                                    Interlocked.Read(ref totalIterations),
                                    errCount));
                            }
                        }
                    }
                    while (intensity < 100 &&
                           dutySw.Elapsed.TotalMilliseconds < targetWorkSliceMs &&
                           swTotal.Elapsed.TotalSeconds < durationSec &&
                           !ctsLocal.IsCancellationRequested);

                    // Duty-cycle intensity pacing over 25ms slices (100% = full continuous load; < 100% yields proportionally)
                    if (intensity < 100 && !ctsLocal.IsCancellationRequested)
                    {
                        double workMs = Math.Max(targetWorkSliceMs, dutySw.Elapsed.TotalMilliseconds);
                        double sleepMs = workMs * ((100.0 - intensity) / intensity);
                        int clampedSleep = Math.Clamp((int)Math.Round(sleepMs), 1, 250);
                        Thread.Sleep(clampedSleep);
                    }
                }
            }, ctsLocal.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        // Progress reporter loop on main worker thread
        while (!Task.WhenAll(tasks).IsCompleted && !ct.IsCancellationRequested)
        {
            double pct = Math.Clamp(swTotal.Elapsed.TotalSeconds / durationSec * 100.0, 0, 99);
            long iters = Interlocked.Read(ref totalIterations);
            long errs = Interlocked.Read(ref totalErrors);
            double rate = iters / Math.Max(0.1, swTotal.Elapsed.TotalSeconds);

            WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                DiagnosticToolKind.CpuStressTest,
                pct,
                $"Stressing CPU ({effectiveWorkload})",
                $"{threads}T @ {intensity}% intensity · {swTotal.Elapsed.TotalSeconds:F0}/{durationSec} s · {errs} error(s)",
                iters,
                errs,
                Math.Round(rate, 1),
                "verified blocks/s",
                errs,
                "errors"));

            try { Task.Delay(500, ct).Wait(ct); } catch { break; }
        }

        ctsLocal.Cancel();
        try { Task.WaitAll(tasks, TimeSpan.FromSeconds(3)); } catch { }
        swTotal.Stop();

        long finalIters = Interlocked.Read(ref totalIterations);
        long finalErrors = Interlocked.Read(ref totalErrors);
        double blocksPerSec = finalIters / Math.Max(0.1, swTotal.Elapsed.TotalSeconds);

        var metrics = new List<DiagnosticMetricItem>
        {
            new("Workload Profile", $"{request.Profile} ({effectiveWorkload})", "", "Configuration"),
            new("Active Threads / Intensity", $"{threads} threads @ {intensity}%", "", "Configuration"),
            new("Verified Compute Blocks", $"{finalIters:N0}", "blocks", "Stability"),
            new("Sustained Throughput", $"{blocksPerSec:F1}", "blocks/s", "Performance"),
            new("Calculation Errors", $"{finalErrors}", "errors", "Stability")
        };

        var state = ct.IsCancellationRequested
            ? DiagnosticRunState.Cancelled
            : (finalErrors > 0 ? DiagnosticRunState.AbortedBySafety : DiagnosticRunState.Completed);

        WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
            DiagnosticToolKind.CpuStressTest, 100, "Finished",
            finalErrors == 0 ? "CPU stability run passed with 0 calculation errors." : $"CPU stress detected {finalErrors} calculation error(s).",
            finalIters, finalErrors, blocksPerSec, "blocks/s", finalErrors, "errors"));

        return new DiagnosticRunRecord
        {
            ToolKind = DiagnosticToolKind.CpuStressTest,
            ToolDisplayName = "CPU Stress Test",
            EngineName = "SystemPulse Pro Deterministic CPU Stress Engine",
            EngineVersion = AppIdentity.Version,
            UpstreamAttribution = "Clean-room MIT deterministic CPU stability engine (AVX2/FMA3/SSE2/FP64/Integer golden-checksum verification). Prime95 (proprietary GIMPS EULA) and stress-ng (GPLv2) excluded per license audit.",
            ExecutedAtUtc = DateTime.UtcNow,
            DurationSeconds = Math.Round(swTotal.Elapsed.TotalSeconds, 2),
            FinalState = state,
            CompletionReason = finalErrors > 0
                ? $"Detected {finalErrors} calculation error(s)"
                : (ct.IsCancellationRequested ? "Stopped by user or safety supervisor" : "Passed with 0 calculation errors"),
            HardwareSummary = $"{Environment.ProcessorCount} Logical CPUs · AVX2={Avx2.IsSupported}, FMA3={Fma.IsSupported}, SSE2={Sse2.IsSupported}",
            ParametersSummary = $"Profile={request.Profile}, Workload={effectiveWorkload}, Threads={threads}, Intensity={intensity}%, Duration={durationSec}s, AffinityMask=0x{request.CoreAffinityMask:X}",
            PrimaryScoreLabel = "Verified Stability Rate",
            PrimaryScoreValue = Math.Round(blocksPerSec, 1),
            PrimaryScoreUnit = "blocks/s",
            ErrorsDetected = finalErrors,
            ErrorSamples = errorSamples.Take(16).ToList(),
            Metrics = metrics,
            Notes = "Read-only stability workload. Does not alter CPU voltages, power limits, boost multipliers, or BIOS settings."
        };
    }

    private static CpuWorkloadKind ResolveSupportedWorkload(CpuWorkloadKind requested) => requested switch
    {
        CpuWorkloadKind.SimdAvx2Fma when !Avx2.IsSupported => Sse2.IsSupported ? CpuWorkloadKind.SimdSse2 : CpuWorkloadKind.FloatingPoint,
        CpuWorkloadKind.SimdSse2 when !Sse2.IsSupported => CpuWorkloadKind.FloatingPoint,
        _ => requested
    };

    private static List<int> DecodeAffinityMask(ulong mask, int maxThreads)
    {
        var list = new List<int>();
        if (mask == 0) return list;
        for (int b = 0; b < 64 && list.Count < maxThreads; b++)
        {
            if ((mask & (1UL << b)) != 0) list.Add(b);
        }
        return list;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong ComputeIntegerBlock(uint seed)
    {
        ulong h = 0xCBF29CE484222325UL ^ seed;
        uint s = seed;
        for (int i = 0; i < 65536; i++)
        {
            s ^= s << 13;
            s ^= s >> 17;
            s ^= s << 5;
            h ^= s;
            h *= 0x100000001B3UL;
        }
        return h;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double ComputeFp64Block(double seed)
    {
        double a = seed, b = 0.9999971, c = 0.0000029, d = 1.1234567;
        for (int i = 0; i < 65536; i++)
        {
            a = Math.FusedMultiplyAdd(a, b, c);
            d = Math.FusedMultiplyAdd(d, 0.9999983, a * 1e-5);
        }
        return a + d;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float ComputeSimdBlock(bool forceSse2)
    {
        const int rounds = 32768;
        if (!forceSse2 && Avx2.IsSupported && Fma.IsSupported)
        {
            var v0 = Vector256.Create(1.0001f, 1.0002f, 1.0003f, 1.0004f, 1.0005f, 1.0006f, 1.0007f, 1.0008f);
            var v1 = Vector256.Create(0.9998f, 0.9997f, 0.9996f, 0.9995f, 0.9994f, 0.9993f, 0.9992f, 0.9991f);
            var mul = Vector256.Create(0.999991f);
            var add = Vector256.Create(0.000009f);
            for (int i = 0; i < rounds; i++)
            {
                v0 = Fma.MultiplyAdd(v0, mul, add);
                v1 = Fma.MultiplyAdd(v1, mul, v0 * 0.00001f);
            }
            var s = Avx.Add(v0, v1);
            float total = 0;
            for (int k = 0; k < 8; k++) total += s.GetElement(k);
            return total;
        }

        if (Sse2.IsSupported)
        {
            var v0 = Vector128.Create(1.0001f, 1.0002f, 1.0003f, 1.0004f);
            var v1 = Vector128.Create(0.9998f, 0.9997f, 0.9996f, 0.9995f);
            var mul = Vector128.Create(0.999991f);
            var add = Vector128.Create(0.000009f);
            for (int i = 0; i < rounds; i++)
            {
                v0 = Sse.Add(Sse.Multiply(v0, mul), add);
                v1 = Sse.Add(Sse.Multiply(v1, mul), Sse.Multiply(v0, Vector128.Create(0.00001f)));
            }
            var s = Sse.Add(v0, v1);
            return s.GetElement(0) + s.GetElement(1) + s.GetElement(2) + s.GetElement(3);
        }

        return (float)ComputeFp64Block(1.0001);
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern nuint SetThreadAffinityMask(nint hThread, nuint dwThreadAffinityMask);
}
