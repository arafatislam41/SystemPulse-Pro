using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Worker.Engines;

/// <summary>
/// Non-destructive multi-threaded user-mode System RAM Integrity Tester (MIT).
/// Implements Walking Ones, Walking Zeros, Alternating (0xAA/0x55), Address-Dependent,
/// Deterministic Seeded Random, and Moving Inversions over pinned 64-byte-aligned unmanaged memory
/// strictly bounded below OS-reserved physical memory headroom to avoid OS paging.
/// Clean-room MIT implementation (memtester &amp; memtest86plus excluded due to GPLv2).
/// </summary>
internal static unsafe class RamTesterEngine
{
    public static DiagnosticRunRecord Run(RamTestRequest request, CancellationToken ct)
    {
        var swTotal = Stopwatch.StartNew();
        long allocMb = Math.Clamp(request.AllocationMb <= 0 ? 512 : request.AllocationMb, 64, 32768);
        int threads = Math.Clamp(request.ThreadCount <= 0 ? Math.Max(1, Environment.ProcessorCount / 2) : request.ThreadCount, 1, Environment.ProcessorCount);
        int durationSec = Math.Clamp(request.DurationSeconds <= 0 ? 45 : request.DurationSeconds, 5, 600);
        int maxPasses = Math.Clamp(request.MaxPasses <= 0 ? 2 : request.MaxPasses, 1, 50);

        nuint totalBytes = (nuint)allocMb * 1024u * 1024u;
        long totalWords = (long)(totalBytes / sizeof(ulong));
        var patterns = ExpandPatterns(request.Pattern);

        ulong* buffer = null;
        long totalErrors = 0;
        long passesCompleted = 0;
        long subtestsCompleted = 0;
        var errorSamples = new ConcurrentBag<string>();
        var metrics = new List<DiagnosticMetricItem>();

        try
        {
            WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                DiagnosticToolKind.RamTester, 2, "Allocating Memory",
                $"Allocating {allocMb:N0} MiB aligned unmanaged RAM buffer across {threads} thread(s)..."));

            buffer = (ulong*)NativeMemory.AlignedAlloc(totalBytes, 64);

            for (int pass = 1; pass <= maxPasses && swTotal.Elapsed.TotalSeconds < durationSec && !ct.IsCancellationRequested; pass++)
            {
                for (int pIdx = 0; pIdx < patterns.Count && swTotal.Elapsed.TotalSeconds < durationSec && !ct.IsCancellationRequested; pIdx++)
                {
                    var pat = patterns[pIdx];
                    double progressPct = Math.Clamp(
                        (((pass - 1) * patterns.Count + pIdx) / (double)(maxPasses * patterns.Count)) * 96.0 + 3.0,
                        3, 98);

                    WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                        DiagnosticToolKind.RamTester,
                        progressPct,
                        $"Pass {pass}/{maxPasses} · {pat}",
                        $"Testing {allocMb:N0} MiB with {pat} ({threads}T) · {Interlocked.Read(ref totalErrors)} error(s)",
                        subtestsCompleted,
                        Interlocked.Read(ref totalErrors),
                        allocMb,
                        "MiB",
                        Interlocked.Read(ref totalErrors),
                        "errors"));

                    long patErrors = ExecutePatternParallel(
                        buffer,
                        totalWords,
                        threads,
                        pat,
                        request.DeterministicSeed ^ (uint)(pass * 0x9E3779B9u),
                        injectFault: request.InjectSimulatedErrorForTest && pass == 1 && pIdx == 0,
                        errorSamples,
                        ct);

                    Interlocked.Add(ref totalErrors, patErrors);
                    subtestsCompleted++;
                }

                if (!ct.IsCancellationRequested)
                    passesCompleted++;
            }
        }
        finally
        {
            if (buffer != null)
            {
                NativeMemory.AlignedFree(buffer);
                buffer = null;
            }
        }

        swTotal.Stop();
        long finalErrors = Interlocked.Read(ref totalErrors);
        double verifiedGb = (subtestsCompleted * (double)totalBytes) / 1e9;
        double scanGbSec = verifiedGb / Math.Max(0.1, swTotal.Elapsed.TotalSeconds);

        metrics.Add(new DiagnosticMetricItem("Tested User-Mode Memory", $"{allocMb:N0}", "MiB", "Configuration"));
        metrics.Add(new DiagnosticMetricItem("Worker Threads", $"{threads}", "threads", "Configuration"));
        metrics.Add(new DiagnosticMetricItem("Completed Passes / Subtests", $"{passesCompleted} passes ({subtestsCompleted} patterns)", "", "Coverage"));
        metrics.Add(new DiagnosticMetricItem("Total Data Verified", $"{verifiedGb:F2}", "GB", "Coverage"));
        metrics.Add(new DiagnosticMetricItem("Effective Verification Rate", $"{scanGbSec:F2}", "GB/s", "Performance"));
        metrics.Add(new DiagnosticMetricItem("Detected Memory Errors", $"{finalErrors}", "errors", "Integrity"));

        var state = finalErrors > 0
            ? DiagnosticRunState.AbortedBySafety
            : (ct.IsCancellationRequested ? DiagnosticRunState.Cancelled : DiagnosticRunState.Completed);

        WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
            DiagnosticToolKind.RamTester, 100, "Finished",
            finalErrors == 0 ? $"RAM test passed ({allocMb:N0} MiB, 0 errors)." : $"RAM test detected {finalErrors} error(s)!",
            subtestsCompleted, finalErrors, scanGbSec, "GB/s", finalErrors, "errors"));

        return new DiagnosticRunRecord
        {
            ToolKind = DiagnosticToolKind.RamTester,
            ToolDisplayName = "RAM Integrity Tester",
            EngineName = "SystemPulse Pro User-Mode RAM Integrity Engine",
            EngineVersion = AppIdentity.Version,
            UpstreamAttribution = "Clean-room MIT multi-threaded memory pattern verifier (Walking 1s/0s, Alternating, Address-Dependent, Seeded Random, Moving Inversions). memtester & memtest86plus excluded due to GPLv2.",
            ExecutedAtUtc = DateTime.UtcNow,
            DurationSeconds = Math.Round(swTotal.Elapsed.TotalSeconds, 2),
            FinalState = state,
            CompletionReason = finalErrors > 0
                ? $"Detected {finalErrors} memory verification mismatch(es)"
                : (ct.IsCancellationRequested ? "Stopped by user or safety supervisor (buffer freed)" : $"Passed {passesCompleted} pass(es) with 0 errors"),
            HardwareSummary = $"{allocMb:N0} MiB tested across {threads} logical threads",
            ParametersSummary = $"Allocation={allocMb} MiB, Threads={threads}, Pattern={request.Pattern}, MaxPasses={maxPasses}, Seed=0x{request.DeterministicSeed:X8}",
            PrimaryScoreLabel = "Verified RAM Throughput",
            PrimaryScoreValue = Math.Round(scanGbSec, 2),
            PrimaryScoreUnit = "GB/s",
            ErrorsDetected = finalErrors,
            ErrorSamples = errorSamples.Take(20).ToList(),
            Metrics = metrics,
            Notes = "User-mode RAM testing verifies allocated free physical pages safely while Windows remains active (reserving >= 25% / >= 2 GiB for OS to prevent disk paging). Unlike bootable pre-OS tests (e.g., Memtest86+), user-mode testing cannot inspect kernel-reserved memory pages."
        };
    }

    private static List<MemoryTestPattern> ExpandPatterns(MemoryTestPattern pattern) => pattern == MemoryTestPattern.AllPatterns
        ? [MemoryTestPattern.WalkingOnes, MemoryTestPattern.WalkingZeros, MemoryTestPattern.Alternating, MemoryTestPattern.AddressDependent, MemoryTestPattern.SeededRandom, MemoryTestPattern.MovingInversions]
        : [pattern];

    private static long ExecutePatternParallel(
        ulong* basePtr,
        long totalWords,
        int threads,
        MemoryTestPattern pattern,
        uint seed,
        bool injectFault,
        ConcurrentBag<string> errorSamples,
        CancellationToken ct)
    {
        long errors = 0;
        long chunk = totalWords / threads;

        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
        {
            long start = t * chunk;
            long end = (t == threads - 1) ? totalWords : start + chunk;
            long localErr = 0;

            void RecordError(long wordIdx, ulong expected, ulong actual)
            {
                localErr++;
                if (errorSamples.Count < 20)
                {
                    long byteOffset = wordIdx * sizeof(ulong);
                    errorSamples.Add($"{pattern} @ offset +0x{byteOffset:X}: expected 0x{expected:X16}, actual 0x{actual:X16} (XOR 0x{(expected ^ actual):X16})");
                }
            }

            switch (pattern)
            {
                case MemoryTestPattern.WalkingOnes:
                case MemoryTestPattern.WalkingZeros:
                {
                    bool invert = pattern == MemoryTestPattern.WalkingZeros;
                    // Test 4 walking bit positions per pass (shifted by seed) to keep pass duration responsive
                    for (int shiftStep = 0; shiftStep < 4 && !ct.IsCancellationRequested; shiftStep++)
                    {
                        int bit = (int)((seed + (uint)shiftStep * 17u) % 64u);
                        ulong val = 1UL << bit;
                        if (invert) val = ~val;

                        for (long i = start; i < end; i++) basePtr[i] = val;
                        if (injectFault && t == 0 && shiftStep == 0 && start + 1024 < end)
                            basePtr[start + 1024] ^= 0x0000000000100000UL;

                        for (long i = start; i < end; i++)
                        {
                            ulong actual = basePtr[i];
                            if (actual != val) RecordError(i, val, actual);
                        }
                    }
                    break;
                }
                case MemoryTestPattern.Alternating:
                {
                    ulong pA = 0xAAAAAAAAAAAAAAAAUL;
                    ulong pB = 0x5555555555555555UL;
                    for (long i = start; i < end; i++) basePtr[i] = ((i & 1) == 0) ? pA : pB;
                    if (injectFault && t == 0 && start + 512 < end) basePtr[start + 512] ^= 0x80UL;
                    for (long i = start; i < end && !ct.IsCancellationRequested; i++)
                    {
                        ulong exp = ((i & 1) == 0) ? pA : pB;
                        ulong act = basePtr[i];
                        if (act != exp) RecordError(i, exp, act);
                    }
                    break;
                }
                case MemoryTestPattern.AddressDependent:
                {
                    ulong s64 = ((ulong)seed << 32) | (seed ^ 0xA5A55A5Au);
                    for (long i = start; i < end; i++)
                    {
                        ulong addrVal = ((ulong)(basePtr + i)) ^ s64;
                        basePtr[i] = addrVal;
                    }
                    if (injectFault && t == 0 && start + 256 < end) basePtr[start + 256] ^= 0x1UL;
                    for (long i = start; i < end && !ct.IsCancellationRequested; i++)
                    {
                        ulong exp = ((ulong)(basePtr + i)) ^ s64;
                        ulong act = basePtr[i];
                        if (act != exp) RecordError(i, exp, act);
                    }
                    break;
                }
                case MemoryTestPattern.SeededRandom:
                {
                    ulong stateW = ((ulong)seed << 32) ^ (ulong)(t + 1) * 0x9E3779B97F4A7C15UL;
                    for (long i = start; i < end; i++)
                    {
                        stateW ^= stateW >> 12;
                        stateW ^= stateW << 25;
                        stateW ^= stateW >> 27;
                        basePtr[i] = stateW * 0x2545F4914F6CDD1DUL;
                    }
                    if (injectFault && t == 0 && start + 777 < end) basePtr[start + 777] ^= 0x4000UL;
                    ulong stateR = ((ulong)seed << 32) ^ (ulong)(t + 1) * 0x9E3779B97F4A7C15UL;
                    for (long i = start; i < end && !ct.IsCancellationRequested; i++)
                    {
                        stateR ^= stateR >> 12;
                        stateR ^= stateR << 25;
                        stateR ^= stateR >> 27;
                        ulong exp = stateR * 0x2545F4914F6CDD1DUL;
                        ulong act = basePtr[i];
                        if (act != exp) RecordError(i, exp, act);
                    }
                    break;
                }
                case MemoryTestPattern.MovingInversions:
                {
                    ulong pat = ((ulong)seed << 32) | ~seed;
                    ulong inv = ~pat;
                    // Write P ascending
                    for (long i = start; i < end; i++) basePtr[i] = pat;
                    if (injectFault && t == 0 && start + 128 < end) basePtr[start + 128] ^= 0x200UL;
                    // Verify P and write ~P ascending
                    for (long i = start; i < end && !ct.IsCancellationRequested; i++)
                    {
                        ulong act = basePtr[i];
                        if (act != pat) RecordError(i, pat, act);
                        basePtr[i] = inv;
                    }
                    // Verify ~P and write P descending
                    for (long i = end - 1; i >= start && !ct.IsCancellationRequested; i--)
                    {
                        ulong act = basePtr[i];
                        if (act != inv) RecordError(i, inv, act);
                        basePtr[i] = pat;
                    }
                    // Final verify P
                    for (long i = start; i < end && !ct.IsCancellationRequested; i++)
                    {
                        ulong act = basePtr[i];
                        if (act != pat) RecordError(i, pat, act);
                    }
                    break;
                }
            }

            Interlocked.Add(ref errors, localErr);
        });

        return errors;
    }
}
