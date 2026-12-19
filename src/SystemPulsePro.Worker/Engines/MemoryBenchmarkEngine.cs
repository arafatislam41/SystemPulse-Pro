using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Worker.Engines;

/// <summary>
/// Native Memory Bandwidth & Latency Benchmark Engine.
/// Pointer-chasing random-access latency, cache-vs-RAM working-set sweep, and NUMA affinity
/// methodology are adapted from microsoft/X-Mem (MIT License, commit 5c2d5c6bf2c899c838bf6af07fadaeb5c0a261e9)
/// and ssvb/tinymembench (MIT License, commit a2cf6d7e382e3aea1eb39173174d9fa28cad15f3).
/// </summary>
internal static unsafe class MemoryBenchmarkEngine
{
    public static DiagnosticRunRecord Run(MemoryBenchmarkRequest request, CancellationToken ct)
    {
        var swTotal = Stopwatch.StartNew();
        int workingSetMb = Math.Clamp(request.WorkingSetMb <= 0 ? 256 : request.WorkingSetMb, 32, 1024);
        int threads = Math.Clamp(request.ThreadCount <= 0 ? Environment.ProcessorCount : request.ThreadCount, 1, Environment.ProcessorCount);
        nuint workingBytes = (nuint)workingSetMb * 1024u * 1024u;
        string simdMode = Avx2.IsSupported ? "AVX2 (256-bit)" : Sse2.IsSupported ? "SSE2 (128-bit)" : "64-bit Scalar";

        var metrics = new List<DiagnosticMetricItem>();

        void Report(double pct, string stage, string msg, double? val = null, string? unit = null) =>
            WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                DiagnosticToolKind.MemoryBenchmark, pct, stage, msg, 0, 0, val, unit));

        if (request.PinNumaNode)
        {
            TryPinProcessToNumaNode((ushort)Math.Max(0, request.NumaNodeIndex));
        }

        // Allocate 64-byte cache-line aligned unmanaged src + dst buffers (strictly freed in finally)
        byte* src = null;
        byte* dst = null;
        try
        {
            Report(5, "Allocating Buffers", $"Allocating {workingSetMb} MiB cache-line aligned unmanaged buffers...");
            src = (byte*)NativeMemory.AlignedAlloc(workingBytes, 64);
            dst = (byte*)NativeMemory.AlignedAlloc(workingBytes, 64);

            // Fault in physical pages cleanly before timing
            ParallelInitPages(src, dst, (long)workingBytes, threads, ct);

            // 1. Multi-thread Sequential Read Bandwidth (Main RAM)
            ct.ThrowIfCancellationRequested();
            Report(18, "Sequential Read (Multi-Thread)", $"Measuring {threads}T sequential read bandwidth ({workingSetMb} MiB)...");
            var mtReadStats = MeasureSequentialReadStats(src, (long)workingBytes, threads, ct);
            double mtReadGb = mtReadStats.MedianGbPerSec;
            metrics.Add(new DiagnosticMetricItem($"Sequential Read ({threads}T, {workingSetMb} MiB)", $"{mtReadGb:F2}", "GB/s", "Main RAM Bandwidth", $"CV {mtReadStats.CoefficientOfVariationPercent:F1}% (n={mtReadStats.SampleCount})"));

            // 2. Multi-thread Sequential Write Bandwidth (Main RAM)
            ct.ThrowIfCancellationRequested();
            Report(32, "Sequential Write (Multi-Thread)", $"Measuring {threads}T sequential write bandwidth ({workingSetMb} MiB)...", mtReadGb, "GB/s");
            var mtWriteStats = MeasureSequentialWriteStats(dst, (long)workingBytes, threads, ct);
            double mtWriteGb = mtWriteStats.MedianGbPerSec;
            metrics.Add(new DiagnosticMetricItem($"Sequential Write ({threads}T, {workingSetMb} MiB)", $"{mtWriteGb:F2}", "GB/s", "Main RAM Bandwidth", $"CV {mtWriteStats.CoefficientOfVariationPercent:F1}% (n={mtWriteStats.SampleCount})"));

            // 3. Multi-thread Memory Copy Bandwidth (Main RAM, total read+write bus traffic)
            ct.ThrowIfCancellationRequested();
            Report(46, "Memory Copy (Multi-Thread)", $"Measuring {threads}T memory copy bandwidth ({workingSetMb} MiB)...", mtWriteGb, "GB/s");
            var mtCopyStats = MeasureMemoryCopyStats(src, dst, (long)workingBytes, threads, ct);
            double mtCopyGb = mtCopyStats.MedianGbPerSec;
            metrics.Add(new DiagnosticMetricItem($"Memory Copy ({threads}T, {workingSetMb} MiB)", $"{mtCopyGb:F2}", "GB/s", "Main RAM Bandwidth", $"CV {mtCopyStats.CoefficientOfVariationPercent:F1}% (n={mtCopyStats.SampleCount})"));

            // 4. Single-thread Sequential Read & Copy (for multi-thread scaling comparison)
            ct.ThrowIfCancellationRequested();
            Report(58, "Single-Thread Scaling", "Measuring 1T baseline sequential read & copy bandwidth...", mtCopyGb, "GB/s");
            double stReadGb = MeasureSequentialReadStats(src, (long)workingBytes, 1, ct).MedianGbPerSec;
            double stCopyGb = MeasureMemoryCopyStats(src, dst, (long)workingBytes, 1, ct).MedianGbPerSec;
            metrics.Add(new DiagnosticMetricItem($"Sequential Read (1T, {workingSetMb} MiB)", $"{stReadGb:F2}", "GB/s", "Multi-Thread Scaling"));
            metrics.Add(new DiagnosticMetricItem($"Memory Copy (1T, {workingSetMb} MiB)", $"{stCopyGb:F2}", "GB/s", "Multi-Thread Scaling"));
            if (stReadGb > 0.1)
                metrics.Add(new DiagnosticMetricItem("Read Bandwidth Scaling (MT / 1T)", $"{(mtReadGb / stReadGb):F2}×", $"1T → {threads}T", "Multi-Thread Scaling"));

            // 5. Cache-Aware Working-Set Sweep (tinymembench + X-Mem methodology: L1 -> L2 -> L3 -> RAM)
            double dramLatencyNs = 0;
            if (request.RunCacheSweep || request.RunRandomLatency)
            {
                var sizes = new (string Label, int Bytes)[]
                {
                    ("32 KiB (L1 Cache)", 32 * 1024),
                    ("256 KiB (L2 Cache)", 256 * 1024),
                    ("4 MiB (L3 Cache)", 4 * 1024 * 1024),
                    ("32 MiB (L3 / DRAM Edge)", 32 * 1024 * 1024),
                    ($"{workingSetMb} MiB (Main RAM)", Math.Min(workingSetMb, 128) * 1024 * 1024)
                };

                for (int s = 0; s < sizes.Length; s++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (label, szBytes) = sizes[s];
                    double pct = 64 + (s / (double)sizes.Length) * 32.0;
                    Report(pct, $"Cache/RAM Sweep — {label}", $"Measuring pointer-chasing latency & read bandwidth at {label}...");

                    if (request.RunCacheSweep)
                    {
                        double bwGb = MeasureSequentialReadStats(src, Math.Min(szBytes, (long)workingBytes), 1, ct, targetMs: 250).MedianGbPerSec;
                        metrics.Add(new DiagnosticMetricItem($"Read Bandwidth @ {label}", $"{bwGb:F2}", "GB/s", "Cache Hierarchy Bandwidth"));
                    }

                    if (request.RunRandomLatency)
                    {
                        double latNs = MeasurePointerChasingLatencyNs(Math.Min(szBytes, 128 * 1024 * 1024), ct);
                        metrics.Add(new DiagnosticMetricItem($"Random Latency @ {label}", $"{latNs:F2}", "ns", "Cache & RAM Latency"));
                        if (s == sizes.Length - 1) dramLatencyNs = latNs;
                    }
                }
            }

            if (dramLatencyNs > 0)
            {
                metrics.Insert(0, new DiagnosticMetricItem("Main RAM Random Latency", $"{dramLatencyNs:F2}", "ns", "Summary"));
            }
            metrics.Insert(0, new DiagnosticMetricItem($"Peak Sequential Read ({threads}T)", $"{mtReadGb:F2}", "GB/s", "Summary"));

            swTotal.Stop();
            WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                DiagnosticToolKind.MemoryBenchmark, 100, "Completed", "Memory benchmark completed cleanly.", 0, 0, mtReadGb, "GB/s", dramLatencyNs > 0 ? dramLatencyNs : null, "ns"));

            return new DiagnosticRunRecord
            {
                ToolKind = DiagnosticToolKind.MemoryBenchmark,
                ToolDisplayName = "Memory Benchmark",
                EngineName = "SystemPulse Pro Memory Bandwidth & Latency Engine",
                EngineVersion = AppIdentity.Version,
                UpstreamAttribution = "Pointer-chasing random latency, cache-vs-RAM working-set sweep & NUMA affinity adapted from microsoft/X-Mem (MIT, commit 5c2d5c6) and ssvb/tinymembench (MIT, commit a2cf6d7).",
                ExecutedAtUtc = DateTime.UtcNow,
                DurationSeconds = Math.Round(swTotal.Elapsed.TotalSeconds, 2),
                FinalState = DiagnosticRunState.Completed,
                CompletionReason = "Completed deterministically",
                HardwareSummary = $"{Environment.ProcessorCount} Logical CPUs · SIMD Engine: {simdMode}",
                ParametersSummary = $"WorkingSet={workingSetMb} MiB, Threads={threads}, CacheSweep={request.RunCacheSweep}, RandomLatency={request.RunRandomLatency}, PinNUMA={request.PinNumaNode}",
                PrimaryScoreLabel = $"Sequential Read ({threads}T)",
                PrimaryScoreValue = Math.Round(mtReadGb, 2),
                PrimaryScoreUnit = "GB/s",
                Metrics = metrics,
                Notes = "Bandwidth reported in decimal GB/s (10^9 B/s) over working sets exceeding L3 cache capacity. Memory Copy counts total bus traffic (read + write = 2× working set). Random latency uses a 64-byte-stride Sattolo single-cycle pointer chain to defeat hardware sequential prefetchers."
            };
        }
        finally
        {
            if (src != null) NativeMemory.AlignedFree(src);
            if (dst != null) NativeMemory.AlignedFree(dst);
        }
    }

    private static void ParallelInitPages(byte* src, byte* dst, long bytes, int threads, CancellationToken ct)
    {
        long chunk = (bytes / threads) & ~63L;
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
        {
            long start = t * chunk;
            long len = (t == threads - 1) ? bytes - start : chunk;
            for (long i = 0; i < len; i += 4096)
            {
                src[start + i] = (byte)(i & 0xFF);
                dst[start + i] = 0x5A;
            }
            ct.ThrowIfCancellationRequested();
        });
    }

    private static BandwidthSampleStatistics MeasureSequentialReadStats(byte* buf, long bytes, int threads, CancellationToken ct, int targetMs = 900)
    {
        return MeasureSynchronizedBandwidth(
            bytes,
            threads,
            bytesPerPass: bytes,
            targetMs,
            ct,
            (start, len, passIdx) => ReadStreamSimd(buf + start, len));
    }

    private static BandwidthSampleStatistics MeasureSequentialWriteStats(byte* buf, long bytes, int threads, CancellationToken ct, int targetMs = 900)
    {
        return MeasureSynchronizedBandwidth(
            bytes,
            threads,
            bytesPerPass: bytes,
            targetMs,
            ct,
            (start, len, passIdx) =>
            {
                WriteStreamSimd(buf + start, len, 0xA5A5A5A55A5A5A5AUL ^ (ulong)passIdx);
                return 0UL;
            });
    }

    private static BandwidthSampleStatistics MeasureMemoryCopyStats(byte* src, byte* dst, long bytes, int threads, CancellationToken ct, int targetMs = 900)
    {
        // Total memory traffic = Read(bytes) + Write(bytes) = 2 * bytes (standard STREAM Copy definition)
        return MeasureSynchronizedBandwidth(
            bytes,
            threads,
            bytesPerPass: 2L * bytes,
            targetMs,
            ct,
            (start, len, passIdx) =>
            {
                CopyStreamSimd(src + start, dst + start, len);
                return 0UL;
            });
    }

    /// <summary>
    /// Executes dedicated OS-thread memory passes across 7 timed windows after warmup,
    /// batching inner iterations for small cache sizes (avoiding per-pass Barrier(ct) L1 distortion)
    /// and returning full median / CV% / sample-count statistics (AUD-016).
    /// </summary>
    private static BandwidthSampleStatistics MeasureSynchronizedBandwidth(
        long totalBytes,
        int threads,
        long bytesPerPass,
        int targetMs,
        CancellationToken ct,
        Func<long, long, int, ulong> kernel)
    {
        long chunk = (totalBytes / threads) & ~255L;
        if (chunk < 256)
        {
            threads = 1;
            chunk = totalBytes & ~255L;
        }

        const int sampleWindows = 7;
        int windowTargetMs = Math.Max(70, targetMs / sampleWindows);
        // Batch small working sets (e.g. 32 KiB L1) so inner loop runs >= 16 MiB before checking timer/barrier
        int innerBatchPasses = (int)Math.Clamp((16L * 1024 * 1024) / Math.Max(1, totalBytes), 1, 2048);

        var samplesGbSec = new List<double>(sampleWindows);
        long sink = 0;

        using var barrier = new Barrier(threads);
        var sw = new Stopwatch();
        long totalWindowBatches = 0;
        int stopWindow = 0;

        var workerThreads = new Thread[threads];
        Exception? workerException = null;

        for (int idx = 0; idx < threads; idx++)
        {
            int t = idx;
            workerThreads[t] = new Thread(() =>
            {
                try
                {
                    long start = t * chunk;
                    long len = (t == threads - 1) ? (totalBytes - start) & ~255L : chunk;
                    ulong localSink = 0;

                    // 2 synchronized warmup passes to stabilize JIT, TLB & boost clocks
                    for (int w = 0; w < 2 && !ct.IsCancellationRequested; w++)
                        localSink ^= kernel(start, len, w);
                    barrier.SignalAndWait(ct);

                    for (int win = 0; win < sampleWindows && !ct.IsCancellationRequested; win++)
                    {
                        if (t == 0)
                        {
                            Interlocked.Exchange(ref totalWindowBatches, 0);
                            Volatile.Write(ref stopWindow, 0);
                            sw.Restart();
                        }
                        barrier.SignalAndWait(ct);

                        long localBatches = 0;
                        while (Volatile.Read(ref stopWindow) == 0 && !ct.IsCancellationRequested)
                        {
                            for (int b = 0; b < innerBatchPasses; b++)
                                localSink ^= kernel(start, len, win * 10000 + (int)localBatches * innerBatchPasses + b);
                            localBatches++;

                            if (t == 0 && sw.ElapsedMilliseconds >= windowTargetMs)
                                Volatile.Write(ref stopWindow, 1);
                        }

                        Interlocked.Add(ref totalWindowBatches, localBatches);
                        barrier.SignalAndWait(ct);

                        if (t == 0)
                        {
                            sw.Stop();
                            long doneBatchesAllThreads = Interlocked.Read(ref totalWindowBatches);
                            if (doneBatchesAllThreads > 0 && sw.Elapsed.TotalSeconds > 1e-6)
                            {
                                // Each thread processed 1/threads of bytesPerPass per pass
                                double bytesPerThreadBatch = ((double)bytesPerPass / threads) * innerBatchPasses;
                                double totalTransferred = bytesPerThreadBatch * doneBatchesAllThreads;
                                samplesGbSec.Add((totalTransferred / 1e9) / sw.Elapsed.TotalSeconds);
                            }
                        }
                        barrier.SignalAndWait(ct);
                    }

                    Interlocked.Add(ref sink, (long)localSink);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { workerException ??= ex; }
            })
            {
                IsBackground = true,
                Name = $"MemBench-{t}"
            };
            workerThreads[t].Start();
        }

        foreach (var wt in workerThreads)
            wt.Join();

        if (workerException is not null)
            throw new InvalidOperationException("Memory benchmark worker failed.", workerException);

        if (sink == long.MinValue) Console.Error.Write(sink);
        return BenchmarkStatisticsMath.ComputeBandwidthStatistics(samplesGbSec);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong ReadStreamSimd(byte* ptr, long len)
    {
        if (Avx2.IsSupported)
        {
            var a0 = Vector256<ulong>.Zero;
            var a1 = Vector256<ulong>.Zero;
            var a2 = Vector256<ulong>.Zero;
            var a3 = Vector256<ulong>.Zero;
            byte* end = ptr + (len & ~127L);
            for (byte* p = ptr; p < end; p += 128)
            {
                a0 = Avx2.Add(a0, Avx.LoadVector256((ulong*)p));
                a1 = Avx2.Add(a1, Avx.LoadVector256((ulong*)(p + 32)));
                a2 = Avx2.Add(a2, Avx.LoadVector256((ulong*)(p + 64)));
                a3 = Avx2.Add(a3, Avx.LoadVector256((ulong*)(p + 96)));
            }
            var s = Avx2.Add(Avx2.Add(a0, a1), Avx2.Add(a2, a3));
            return s.GetElement(0) + s.GetElement(1) + s.GetElement(2) + s.GetElement(3);
        }

        ulong sum = 0;
        ulong* up = (ulong*)ptr;
        long count = len / 8;
        for (long i = 0; i < count; i += 4)
            sum += up[i] + up[i + 1] + up[i + 2] + up[i + 3];
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteStreamSimd(byte* ptr, long len, ulong val)
    {
        if (Avx2.IsSupported)
        {
            var v = Vector256.Create(val);
            byte* end = ptr + (len & ~127L);
            for (byte* p = ptr; p < end; p += 128)
            {
                Avx.Store((ulong*)p, v);
                Avx.Store((ulong*)(p + 32), v);
                Avx.Store((ulong*)(p + 64), v);
                Avx.Store((ulong*)(p + 96), v);
            }
            return;
        }

        ulong* up = (ulong*)ptr;
        long count = len / 8;
        for (long i = 0; i < count; i += 4)
        {
            up[i] = val;
            up[i + 1] = val;
            up[i + 2] = val;
            up[i + 3] = val;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CopyStreamSimd(byte* src, byte* dst, long len)
    {
        if (Avx2.IsSupported)
        {
            byte* end = src + (len & ~127L);
            byte* d = dst;
            for (byte* s = src; s < end; s += 128, d += 128)
            {
                var v0 = Avx.LoadVector256((ulong*)s);
                var v1 = Avx.LoadVector256((ulong*)(s + 32));
                var v2 = Avx.LoadVector256((ulong*)(s + 64));
                var v3 = Avx.LoadVector256((ulong*)(s + 96));
                Avx.Store((ulong*)d, v0);
                Avx.Store((ulong*)(d + 32), v1);
                Avx.Store((ulong*)(d + 64), v2);
                Avx.Store((ulong*)(d + 96), v3);
            }
            return;
        }

        Buffer.MemoryCopy(src, dst, len, len);
    }

    /// <summary>
    /// Sattolo single-cycle Fisher-Yates pointer-chasing latency measurement over 64-byte cache-line
    /// strides (adapted from microsoft/X-Mem LatencyBenchmark & ssvb/tinymembench, MIT).
    /// Defeats hardware sequential stride prefetchers by creating one single random Hamiltonian cycle.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double MeasurePointerChasingLatencyNs(int workingSetBytes, CancellationToken ct)
    {
        const int strideBytes = 64; // 64-byte x86/ARM cache line
        int nodeCount = Math.Max(64, workingSetBytes / strideBytes);
        int intsPerNode = strideBytes / sizeof(int);

        int* chain = (int*)NativeMemory.AlignedAlloc((nuint)nodeCount * strideBytes, 64);
        try
        {
            // Build single-cycle Sattolo permutation of [0 .. nodeCount-1]
            var order = new int[nodeCount];
            for (int i = 0; i < nodeCount; i++) order[i] = i;

            var rng = new Random(0x5EED120);
            for (int i = nodeCount - 1; i > 0; i--)
            {
                int j = rng.Next(0, i); // strictly < i guarantees a single Hamiltonian cycle
                (order[i], order[j]) = (order[j], order[i]);
            }

            // Link chain: node order[k] -> offset of node order[k+1]
            for (int i = 0; i < nodeCount; i++)
            {
                int nextNode = order[(i + 1) % nodeCount];
                chain[order[i] * intsPerNode] = nextNode * intsPerNode;
            }

            // Warmup chase
            int idx = 0;
            for (int w = 0; w < Math.Min(nodeCount, 4096); w++)
                idx = chain[idx];

            // Choose step count so each working set measures cleanly in ~150-350 ms
            int steps = workingSetBytes <= 256 * 1024 ? 8_000_000
                : workingSetBytes <= 8 * 1024 * 1024 ? 3_000_000
                : 1_500_000;

            double bestNs = double.MaxValue;
            for (int run = 0; run < 3 && !ct.IsCancellationRequested; run++)
            {
                var sw = Stopwatch.StartNew();
                int cur = idx;
                // 8x unrolled strictly-dependent pointer chase (cannot execute out-of-order!)
                int outer = steps / 8;
                for (int i = 0; i < outer; i++)
                {
                    cur = chain[cur];
                    cur = chain[cur];
                    cur = chain[cur];
                    cur = chain[cur];
                    cur = chain[cur];
                    cur = chain[cur];
                    cur = chain[cur];
                    cur = chain[cur];
                }
                sw.Stop();
                idx = cur;
                double ns = (sw.Elapsed.TotalNanoseconds) / (outer * 8.0);
                if (ns > 0.2 && ns < bestNs) bestNs = ns;
            }

            if (idx == int.MinValue) Console.Error.Write(idx);
            return bestNs == double.MaxValue ? 0 : bestNs;
        }
        finally
        {
            NativeMemory.AlignedFree(chain);
        }
    }

    private static void TryPinProcessToNumaNode(ushort numaNode)
    {
        try
        {
            if (GetNumaNodeProcessorMaskEx(numaNode, out var aff) && aff.Mask != 0)
            {
                SetThreadAffinityMask(GetCurrentThread(), (nuint)aff.Mask);
            }
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GROUP_AFFINITY
    {
        public ulong Mask;
        public ushort Group;
        public ushort Reserved0;
        public ushort Reserved1;
        public ushort Reserved2;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumaNodeProcessorMaskEx(ushort node, out GROUP_AFFINITY processorMask);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern nuint SetThreadAffinityMask(nint hThread, nuint dwThreadAffinityMask);
}
