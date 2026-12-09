// Benchmark methodology aligned with official CrystalDiskMark v9.0.3 (https://github.com/hiyohiyo/CrystalDiskMark, MIT License)
// and official Microsoft DiskSpd (https://github.com/microsoft/diskspd, MIT License source).

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Diagnostics;

public sealed class DiskSpdBenchmarkService : IBenchmarkService
{
    private const long MinimumHeadroomBytes = 1_073_741_824L; // 1 GiB mandatory free-space headroom
    private const FileOptions FileFlagNoBuffering = (FileOptions)0x20000000;
    private const uint FSCTL_SET_COMPRESSION = 0x0009C040;
    private const ushort COMPRESSION_FORMAT_NONE = 0x0000;
    private const int AlignmentBytes = 4096;

    public string? ResolveDiskSpdPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            return configuredPath;

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? Path.DirectorySeparatorChar.ToString();
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "tools", "diskspd", "amd64", "diskspd.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "diskspd", "diskspd.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "diskspd.exe")
        };
        if (!string.IsNullOrWhiteSpace(programFiles))
            candidates.Add(Path.Combine(programFiles, "DiskSpd", "diskspd.exe"));
        candidates.Add(Path.Combine(systemRoot, "Tools", "DiskSpd", "amd64", "diskspd.exe"));

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            candidates.Add(Path.Combine(dir, "diskspd.exe"));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<BenchmarkRunResult> RunBenchmarkAsync(
        BenchmarkRequest request,
        string? configuredDiskSpdPath,
        IProgress<BenchmarkProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        bool effectiveReadOnly = CrystalDiskMarkMethodology.IsEffectiveReadOnly(request);

        // 1. Strict non-destructive path validation
        var targetRoot = string.IsNullOrWhiteSpace(request.CustomDirectory)
            ? request.TargetDriveRoot
            : request.CustomDirectory;

        if (string.IsNullOrWhiteSpace(targetRoot) ||
            targetRoot.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase) ||
            targetRoot.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase))
        {
            return FailedResult(request, "Raw physical device benchmarking is permanently disabled for data safety. Select a mounted filesystem drive or folder.");
        }

        // 2. Unhealthy-drive safety guard: ALWAYS enforced (even in zero-write Read-Only Mode)
        if (request.TargetPhysicalDrive is not null)
        {
            var safety = DriveBenchmarkSafetyPolicy.EvaluateDrive(request.TargetPhysicalDrive, targetRoot);
            if (!safety.IsSafeToBenchmark && (safety.IsHardBlockedCritical || !request.AllowUnhealthyDriveOverride))
            {
                return FailedResult(request, safety.SummaryMessage);
            }
        }

        // 3. Strict Read-Only consent gate: NEVER silently create or write scratch files in Read-Only Mode
        var roCheck = CrystalDiskMarkMethodology.ValidateReadOnlySafety(request);
        if (!roCheck.IsAllowed)
        {
            return FailedResult(request, roCheck.BlockReason ?? "Read-Only Mode requires an existing file or explicit scratch-file creation consent.");
        }

        int sizeMb = Math.Clamp(request.TestFileSizeMb, 32, 4096);
        int durationSec = Math.Clamp(request.DurationSecondsPerPhase, 2, 30);
        int passCount = Math.Clamp(request.PassCount, 1, 5);
        int intervalSec = Math.Clamp(request.IntervalSeconds, 0, 30);
        bool runWarmup = request.IncludeWarmupPass || CrystalDiskMarkMethodology.IsCrystalDiskMarkPreset(request.Preset);
        long sizeBytes = sizeMb * 1024L * 1024L;

        string? workDir = null;
        string targetFilePath;
        bool createdTempFile = false;

        if (roCheck.UsesExistingFile)
        {
            targetFilePath = Path.GetFullPath(request.ExistingReadOnlyFilePath!.Trim());
            var fi = new FileInfo(targetFilePath);
            sizeBytes = (fi.Length / AlignmentBytes) * AlignmentBytes;
            sizeMb = (int)Math.Max(1, sizeBytes / (1024L * 1024L));
        }
        else
        {
            try
            {
                var rootInfo = new DriveInfo(Path.GetPathRoot(targetRoot) ?? targetRoot);
                if (!rootInfo.IsReady)
                    return FailedResult(request, $"Target drive '{targetRoot}' is not ready.");

                long requiredFree = (sizeBytes * 2) + MinimumHeadroomBytes;
                if (rootInfo.AvailableFreeSpace < requiredFree)
                {
                    return FailedResult(request,
                        $"Insufficient free space on {rootInfo.Name}. Available: {MetricFormatter.FormatBytes(rootInfo.AvailableFreeSpace)}, Required (with 1 GB safety margin): {MetricFormatter.FormatBytes(requiredFree)}.");
                }

                // Use user-writable safe folder inside target drive
                var baseDir = string.IsNullOrWhiteSpace(request.CustomDirectory)
                    ? (rootInfo.Name.Equals(Path.GetPathRoot(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                        ? Path.GetTempPath()
                        : rootInfo.Name)
                    : request.CustomDirectory;

                workDir = Path.Combine(baseDir, $"SystemPulsePro_Bench_{Guid.NewGuid():N}");
                Directory.CreateDirectory(workDir);
                targetFilePath = Path.Combine(workDir, "benchmark_scratch.tmp");
                createdTempFile = true;
            }
            catch (Exception ex)
            {
                return FailedResult(request, $"Cannot create safe temporary benchmark folder on '{targetRoot}': {ex.Message}");
            }
        }

        string? diskSpdPath = ResolveDiskSpdPath(configuredDiskSpdPath);
        bool useDiskSpd = !string.IsNullOrWhiteSpace(diskSpdPath);
        string engineLabel = useDiskSpd
            ? "Microsoft DiskSpd (CrystalDiskMark-compatible)"
            : "Built-in Unbuffered Async I/O Engine (CrystalDiskMark-compatible)";

        var phases = new List<BenchmarkPhaseResult>();

        try
        {
            if (createdTempFile)
            {
                string patternLabel = request.TestDataPattern == BenchmarkTestDataPattern.AllZeroFill ? "0Fill" : "Random";
                progress?.Report(new("Preparing Scratch File", 5,
                    $"Creating non-destructive {sizeMb} MiB ({patternLabel}, uncompressed) temporary scratch file..."));
                await CreateScratchFileAsync(targetFilePath, sizeBytes, request.TestDataPattern, cancellationToken);
            }
            else
            {
                progress?.Report(new("Zero-Write Read-Only Mode", 8,
                    $"Using existing readable file ({sizeMb} MiB) with 0 bytes written..."));
            }

            var plan = CrystalDiskMarkMethodology.BuildWorkloadPlan(request, durationSec);
            for (int i = 0; i < plan.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = plan[i];
                double basePct = 10.0 + ((double)i / plan.Count) * 85.0;

                // CrystalDiskMark DiskBench.cpp lines 898-933: optional warm-up pass (j=0) + passCount measured passes
                if (runWarmup && passCount >= 1)
                {
                    var warmupSpec = item with { DurationSeconds = Math.Min(2, item.DurationSeconds) };
                    progress?.Report(new(item.Name, basePct, $"Warming up {item.Name} ({item.BlockSizeKb} KB, Q{item.QueueDepth}T{item.Threads})..."));
                    _ = useDiskSpd
                        ? await RunDiskSpdPhaseAsync(diskSpdPath!, targetFilePath, warmupSpec, request.TestDataPattern, request.UseDecimalMegabytes, cancellationToken)
                        : await RunNativeUnbufferedPhaseAsync(targetFilePath, sizeBytes, warmupSpec, request.TestDataPattern, request.UseDecimalMegabytes, cancellationToken);
                }

                var measuredPasses = new List<BenchmarkPhaseResult>(passCount);
                for (int pass = 1; pass <= passCount; pass++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string passTag = passCount > 1 ? $" (Pass {pass}/{passCount})" : string.Empty;
                    progress?.Report(new(item.Name, basePct + (pass / (double)passCount) * (80.0 / plan.Count),
                        $"Running {item.Name}{passTag} ({item.BlockSizeKb} KB, Q{item.QueueDepth}T{item.Threads}) using {engineLabel}..."));

                    BenchmarkPhaseResult? passResult = useDiskSpd
                        ? await RunDiskSpdPhaseAsync(diskSpdPath!, targetFilePath, item, request.TestDataPattern, request.UseDecimalMegabytes, cancellationToken)
                        : await RunNativeUnbufferedPhaseAsync(targetFilePath, sizeBytes, item, request.TestDataPattern, request.UseDecimalMegabytes, cancellationToken);

                    if (passResult is not null)
                        measuredPasses.Add(passResult);
                }

                var aggregated = CrystalDiskMarkMethodology.AggregatePasses(measuredPasses);
                if (aggregated is not null)
                    phases.Add(aggregated);

                if (intervalSec > 0 && i + 1 < plan.Count)
                {
                    progress?.Report(new("Interval Cooldown", basePct + (82.0 / plan.Count), $"Cooling down ({intervalSec}s interval)..."));
                    await Task.Delay(TimeSpan.FromSeconds(intervalSec), cancellationToken);
                }
            }

            if (createdTempFile)
                progress?.Report(new("Cleaning Up", 98, "Removing temporary benchmark scratch file..."));

            var seqRead = phases.FirstOrDefault(p => p.PhaseName.Contains("SEQ", StringComparison.OrdinalIgnoreCase) && p.PhaseName.Contains("Read", StringComparison.OrdinalIgnoreCase));
            var seqWrite = phases.FirstOrDefault(p => p.PhaseName.Contains("SEQ", StringComparison.OrdinalIgnoreCase) && p.PhaseName.Contains("Write", StringComparison.OrdinalIgnoreCase));
            var randRead = phases.FirstOrDefault(p => p.PhaseName.Contains("4K", StringComparison.OrdinalIgnoreCase) && p.PhaseName.Contains("Read", StringComparison.OrdinalIgnoreCase));
            var randWrite = phases.FirstOrDefault(p => p.PhaseName.Contains("4K", StringComparison.OrdinalIgnoreCase) && p.PhaseName.Contains("Write", StringComparison.OrdinalIgnoreCase));

            string unitNote = request.UseDecimalMegabytes ? "decimal MB/s (10^6 B/s, CrystalDiskMark convention)" : "binary MiB/s";
            string fileModeNote = createdTempFile
                ? (effectiveReadOnly
                    ? "Consented one-time temporary scratch file (auto-deleted); zero benchmark write phases."
                    : "Isolated uncompressed temporary scratch file (auto-deleted).")
                : "Strictly zero-write Read-Only mode against user-selected existing file (untouched).";

            return new BenchmarkRunResult
            {
                ExecutedAtUtc = DateTime.UtcNow,
                TargetDrive = Path.GetPathRoot(roCheck.UsesExistingFile ? targetFilePath : targetRoot) ?? targetRoot,
                DriveModel = roCheck.UsesExistingFile ? Path.GetFileName(targetFilePath) : targetRoot,
                EngineUsed = engineLabel,
                TestFileSizeMb = sizeMb,
                DurationSecondsPerPhase = durationSec,
                ReadOnlyMode = effectiveReadOnly,
                SequentialReadMbPerSec = seqRead?.ThroughputMbPerSec,
                SequentialWriteMbPerSec = seqWrite?.ThroughputMbPerSec,
                Random4KReadMbPerSec = randRead?.ThroughputMbPerSec,
                Random4KWriteMbPerSec = randWrite?.ThroughputMbPerSec,
                Random4KReadIops = randRead?.Iops,
                Random4KWriteIops = randWrite?.Iops,
                Random4KReadLatencyMs = randRead?.AverageLatencyMs,
                Random4KWriteLatencyMs = randWrite?.AverageLatencyMs,
                Phases = phases,
                Notes = useDiskSpd
                    ? $"Official Microsoft DiskSpd (-S -ag -L -Rxml, {unitNote}, {passCount} pass(es)). {fileModeNote}"
                    : $"Built-in unbuffered async overlapped I/O ({unitNote}, {passCount} pass(es)). {fileModeNote} Configure official diskspd.exe in Settings for Microsoft DiskSpd.",
                Succeeded = phases.Count > 0,
                ErrorMessage = phases.Count == 0 ? "Benchmark produced no valid measurements." : null
            };
        }
        catch (OperationCanceledException)
        {
            return FailedResult(request, createdTempFile
                ? "Benchmark cancelled by user. Temporary files cleaned up."
                : "Benchmark cancelled by user. Existing read-only file was not modified.");
        }
        catch (Exception ex)
        {
            return FailedResult(request, $"Benchmark failed: {ex.Message}");
        }
        finally
        {
            if (createdTempFile && workDir is not null)
            {
                TryCleanupWorkDir(targetFilePath, workDir);
                progress?.Report(new("Complete", 100, "Temporary benchmark files safely removed."));
            }
            else
            {
                progress?.Report(new("Complete", 100, "Zero-write Read-Only benchmark finished (existing file untouched)."));
            }
        }
    }

    private static async Task<BenchmarkPhaseResult?> RunDiskSpdPhaseAsync(
        string diskSpdExe,
        string filePath,
        BenchmarkWorkloadSpec spec,
        BenchmarkTestDataPattern pattern,
        bool useDecimalMegabytes,
        CancellationToken ct)
    {
        string args = CrystalDiskMarkMethodology.BuildDiskSpdArguments(spec, filePath, pattern, warmupSeconds: 0);

        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = diskSpdExe,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        if (!proc.Start())
            return null;

        try
        {
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            var xml = await stdoutTask;
            return DiskSpdXmlParser.ParsePhaseResult(
                xml, spec.Name, spec.AccessPattern, spec.BlockSizeKb, spec.QueueDepth, spec.Threads, spec.IsWrite, useDecimalMegabytes);
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Built-in CrystalDiskMark-compatible unbuffered overlapped async I/O engine using
    /// FILE_FLAG_NO_BUFFERING | FILE_FLAG_OVERLAPPED and real concurrent Queue Depth (Q) x Threads (T)
    /// over 4096-byte-aligned buffers so Windows page-cache RAM does not distort throughput.
    /// </summary>
    private static async Task<BenchmarkPhaseResult> RunNativeUnbufferedPhaseAsync(
        string filePath,
        long fileSizeBytes,
        BenchmarkWorkloadSpec spec,
        BenchmarkTestDataPattern pattern,
        bool useDecimalMegabytes,
        CancellationToken ct)
    {
        int blockSize = spec.BlockSizeKb * 1024;
        long alignedSizeBytes = Math.Max(blockSize, (fileSizeBytes / blockSize) * blockSize);
        long maxBlocks = Math.Max(1, alignedSizeBytes / blockSize);
        int threadCount = Math.Clamp(spec.Threads, 1, 16);
        int queueDepth = Math.Clamp(spec.QueueDepth, 1, 32);

        long totalOps = 0;
        long totalBytes = 0;
        var latencySamples = new List<double>(4096);
        object latLock = new();

        var access = spec.IsWrite ? FileAccess.Write : FileAccess.Read;
        var share = spec.IsWrite ? FileShare.ReadWrite : FileShare.Read;

        // Try strict unbuffered async I/O first (matches CrystalDiskMark / DiskSpd -S: FILE_FLAG_NO_BUFFERING
        // without forcing per-IO hardware FUA WriteThrough); fall back to async WriteThrough/RandomAccess if FS forbids NO_BUFFERING.
        SafeFileHandle? probeHandle = null;
        bool usingUnbuffered = false;
        try
        {
            var unbufOpts = FileFlagNoBuffering | FileOptions.Asynchronous;
            probeHandle = File.OpenHandle(filePath, FileMode.Open, access, share, unbufOpts);
            usingUnbuffered = true;
        }
        catch
        {
            probeHandle?.Dispose();
            var fallbackOpts = FileOptions.Asynchronous | (spec.IsWrite ? FileOptions.WriteThrough : (spec.IsRandom ? FileOptions.RandomAccess : FileOptions.SequentialScan));
            probeHandle = File.OpenHandle(filePath, FileMode.Open, access, share, fallbackOpts);
            usingUnbuffered = false;
        }

        using var handle = probeHandle;
        var swTotal = Stopwatch.StartNew();
        long durationMs = spec.DurationSeconds * 1000L;
        long sharedSeqBlock = 0;

        var workerTasks = new Task[threadCount];
        for (int t = 0; t < threadCount; t++)
        {
            int tIdx = t;
            workerTasks[t] = Task.Run(async () =>
            {
                var rng = new Random(unchecked(Environment.TickCount * 31 + tIdx * 997));
                var localLatencies = new List<double>(512);
                long localOps = 0;
                long localBytes = 0;
                long localSeqBlock = (tIdx * Math.Max(1, maxBlocks / threadCount)) % maxBlocks;

                // Allocate Q page-aligned pinned buffers for real concurrent overlapped I/O
                var buffers = new AlignedPinnedBuffer[queueDepth];
                for (int q = 0; q < queueDepth; q++)
                {
                    buffers[q] = new AlignedPinnedBuffer(blockSize, AlignmentBytes);
                    if (spec.IsWrite)
                    {
                        if (pattern == BenchmarkTestDataPattern.AllZeroFill)
                            buffers[q].Memory.Span.Clear();
                        else
                            RandomNumberGenerator.Fill(buffers[q].Memory.Span);
                    }
                }

                long NextOffset()
                {
                    if (spec.IsRandom)
                        return rng.NextInt64(0, maxBlocks) * blockSize;

                    if (threadCount > 1)
                    {
                        long b = Interlocked.Increment(ref sharedSeqBlock) - 1;
                        return (b % maxBlocks) * blockSize;
                    }

                    long cur = localSeqBlock;
                    localSeqBlock = (localSeqBlock + 1) % maxBlocks;
                    return cur * blockSize;
                }

                async Task RunSlotAsync(int slotIdx)
                {
                    var buf = buffers[slotIdx].Memory;
                    var opSw = new Stopwatch();
                    while (swTotal.ElapsedMilliseconds < durationMs && !ct.IsCancellationRequested)
                    {
                        long offset = NextOffset();
                        opSw.Restart();
                        int transferred;
                        if (spec.IsWrite)
                        {
                            await RandomAccess.WriteAsync(handle, buf, offset, ct).ConfigureAwait(false);
                            transferred = blockSize;
                        }
                        else
                        {
                            transferred = await RandomAccess.ReadAsync(handle, buf, offset, ct).ConfigureAwait(false);
                        }
                        opSw.Stop();

                        if (transferred <= 0)
                            continue;

                        long opsNow = Interlocked.Increment(ref localOps);
                        Interlocked.Add(ref localBytes, transferred);

                        if (opsNow <= 400 || (opsNow & 15) == 0)
                        {
                            lock (localLatencies)
                            {
                                if (localLatencies.Count < 1500)
                                    localLatencies.Add(opSw.Elapsed.TotalMilliseconds);
                            }
                        }
                    }
                }

                var slotTasks = new Task[queueDepth];
                for (int q = 0; q < queueDepth; q++)
                    slotTasks[q] = RunSlotAsync(q);

                await Task.WhenAll(slotTasks).ConfigureAwait(false);

                Interlocked.Add(ref totalOps, localOps);
                Interlocked.Add(ref totalBytes, localBytes);
                lock (latLock) latencySamples.AddRange(localLatencies);
            }, ct);
        }

        await Task.WhenAll(workerTasks).ConfigureAwait(false);
        swTotal.Stop();

        double elapsedSec = Math.Max(0.001, swTotal.Elapsed.TotalSeconds);
        double mbPerSec = CrystalDiskMarkMethodology.ComputeThroughputMbPerSec(totalBytes, elapsedSec, useDecimalMegabytes);
        double iops = totalOps / elapsedSec;

        double? avgLat = null, p50 = null, p99 = null;
        if (latencySamples.Count > 0)
        {
            latencySamples.Sort();
            avgLat = Math.Round(latencySamples.Average(), 3);
            p50 = Math.Round(latencySamples[(int)(latencySamples.Count * 0.50)], 3);
            p99 = Math.Round(latencySamples[Math.Min(latencySamples.Count - 1, (int)(latencySamples.Count * 0.99))], 3);
        }

        return new BenchmarkPhaseResult(
            spec.Name,
            spec.AccessPattern,
            spec.BlockSizeKb,
            queueDepth,
            threadCount,
            Math.Round(mbPerSec, 2),
            Math.Round(iops, 1),
            avgLat,
            p50,
            p99,
            usingUnbuffered ? "Built-in Unbuffered Async I/O" : "Built-in Safe Async I/O");
    }

    private static async Task CreateScratchFileAsync(
        string path,
        long sizeBytes,
        BenchmarkTestDataPattern pattern,
        CancellationToken ct)
    {
        const int chunkSize = 1024 * 1024; // 1 MiB (4096-byte aligned)
        var aligned = new AlignedPinnedBuffer(chunkSize, AlignmentBytes);
        if (pattern == BenchmarkTestDataPattern.AllZeroFill)
            aligned.Memory.Span.Clear();
        else
            RandomNumberGenerator.Fill(aligned.Memory.Span);

        // Pre-allocate & disable NTFS compression (CrystalDiskMark DiskBench.cpp lines 648-664)
        using var handle = File.OpenHandle(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            FileOptions.Asynchronous | FileOptions.WriteThrough,
            preallocationSize: sizeBytes);

        TryDisableNtfsCompression(handle);
        RandomAccess.SetLength(handle, sizeBytes);

        long written = 0;
        while (written < sizeBytes)
        {
            ct.ThrowIfCancellationRequested();
            int toWrite = (int)Math.Min(chunkSize, sizeBytes - written);
            await RandomAccess.WriteAsync(handle, aligned.Memory.Slice(0, toWrite), written, ct).ConfigureAwait(false);
            written += toWrite;
        }
    }

    private static void TryDisableNtfsCompression(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            ushort compressionFormat = COMPRESSION_FORMAT_NONE;
            _ = DeviceIoControl(handle, FSCTL_SET_COMPRESSION, ref compressionFormat, sizeof(ushort), IntPtr.Zero, 0, out _, IntPtr.Zero);
        }
        catch { }
    }

    private static void TryCleanupWorkDir(string tempFile, string workDir)
    {
        try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
    }

    private static BenchmarkRunResult FailedResult(BenchmarkRequest request, string message) => new()
    {
        ExecutedAtUtc = DateTime.UtcNow,
        TargetDrive = request.TargetDriveRoot,
        TestFileSizeMb = request.TestFileSizeMb,
        DurationSecondsPerPhase = request.DurationSecondsPerPhase,
        ReadOnlyMode = CrystalDiskMarkMethodology.IsEffectiveReadOnly(request),
        Succeeded = false,
        ErrorMessage = message
    };

    private sealed class AlignedPinnedBuffer
    {
        private readonly byte[] _pinnedBacking;
        public Memory<byte> Memory { get; }

        public AlignedPinnedBuffer(int length, int alignment)
        {
            _pinnedBacking = GC.AllocateArray<byte>(length + alignment, pinned: true);
            nint baseAddr = Marshal.UnsafeAddrOfPinnedArrayElement(_pinnedBacking, 0);
            int misalignment = (int)((ulong)baseAddr % (ulong)alignment);
            int offset = misalignment == 0 ? 0 : alignment - misalignment;
            Memory = _pinnedBacking.AsMemory(offset, length);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref ushort lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);
}
