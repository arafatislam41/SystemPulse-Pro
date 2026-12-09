using System.Diagnostics;
using System.Security.Cryptography;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Diagnostics;

public sealed class DiskSpdBenchmarkService : IBenchmarkService
{
    private const long MinimumHeadroomBytes = 1_073_741_824L; // 1 GiB mandatory free-space headroom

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
        // Strict non-destructive path validation
        var targetRoot = string.IsNullOrWhiteSpace(request.CustomDirectory)
            ? request.TargetDriveRoot
            : request.CustomDirectory;

        if (string.IsNullOrWhiteSpace(targetRoot) ||
            targetRoot.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase) ||
            targetRoot.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase))
        {
            return FailedResult(request, "Raw physical device benchmarking is permanently disabled for data safety. Select a mounted filesystem drive or folder.");
        }

        // Unhealthy-drive safety guard: block benchmarks by default on drives with SMART faults
        if (request.TargetPhysicalDrive is not null)
        {
            var safety = Core.Analytics.DriveBenchmarkSafetyPolicy.EvaluateDrive(request.TargetPhysicalDrive, targetRoot);
            if (!safety.IsSafeToBenchmark && (safety.IsHardBlockedCritical || !request.AllowUnhealthyDriveOverride))
            {
                return FailedResult(request, safety.SummaryMessage);
            }
        }

        int sizeMb = Math.Clamp(request.TestFileSizeMb, 32, 4096);
        int durationSec = Math.Clamp(request.DurationSecondsPerPhase, 2, 30);
        long sizeBytes = sizeMb * 1024L * 1024L;

        string workDir;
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
        }
        catch (Exception ex)
        {
            return FailedResult(request, $"Cannot create safe temporary benchmark folder on '{targetRoot}': {ex.Message}");
        }

        string tempFilePath = Path.Combine(workDir, "benchmark_scratch.tmp");
        string? diskSpdPath = ResolveDiskSpdPath(configuredDiskSpdPath);
        bool useDiskSpd = !string.IsNullOrWhiteSpace(diskSpdPath);
        string engineLabel = useDiskSpd
            ? "Microsoft DiskSpd"
            : "Built-in Safe Direct I/O Engine (DiskSpd not installed)";

        var phases = new List<BenchmarkPhaseResult>();

        try
        {
            progress?.Report(new("Preparing Scratch File", 5, $"Creating non-destructive {sizeMb} MB temporary file in {workDir}..."));
            await CreateScratchFileAsync(tempFilePath, sizeBytes, cancellationToken);

            var plan = BuildWorkloadPlan(request, durationSec);
            for (int i = 0; i < plan.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = plan[i];
                double pct = 10.0 + ((double)i / plan.Count) * 85.0;
                progress?.Report(new(item.Name, pct, $"Running {item.Name} ({item.BlockSizeKb} KB, Q{item.QueueDepth}T{item.Threads}) using {engineLabel}..."));

                BenchmarkPhaseResult? result = useDiskSpd
                    ? await RunDiskSpdPhaseAsync(diskSpdPath!, tempFilePath, item, cancellationToken)
                    : await RunNativeSafePhaseAsync(tempFilePath, sizeBytes, item, cancellationToken);

                if (result is not null)
                    phases.Add(result);
            }

            progress?.Report(new("Cleaning Up", 98, "Removing temporary benchmark scratch file..."));

            var seqRead = phases.FirstOrDefault(p => p.PhaseName.Contains("Seq", StringComparison.OrdinalIgnoreCase) && p.PhaseName.Contains("Read", StringComparison.OrdinalIgnoreCase));
            var seqWrite = phases.FirstOrDefault(p => p.PhaseName.Contains("Seq", StringComparison.OrdinalIgnoreCase) && p.PhaseName.Contains("Write", StringComparison.OrdinalIgnoreCase));
            var randRead = phases.FirstOrDefault(p => p.PhaseName.Contains("4K", StringComparison.OrdinalIgnoreCase) && p.PhaseName.Contains("Read", StringComparison.OrdinalIgnoreCase));
            var randWrite = phases.FirstOrDefault(p => p.PhaseName.Contains("4K", StringComparison.OrdinalIgnoreCase) && p.PhaseName.Contains("Write", StringComparison.OrdinalIgnoreCase));

            return new BenchmarkRunResult
            {
                ExecutedAtUtc = DateTime.UtcNow,
                TargetDrive = Path.GetPathRoot(targetRoot) ?? targetRoot,
                DriveModel = targetRoot,
                EngineUsed = engineLabel,
                TestFileSizeMb = sizeMb,
                DurationSecondsPerPhase = durationSec,
                ReadOnlyMode = request.ReadOnlyMode || request.Preset == BenchmarkPreset.ThoroughReadOnly,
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
                    ? "Executed via official Microsoft DiskSpd (-Sh -L -Rxml) against an isolated temporary scratch file."
                    : "Executed via SystemPulse Pro built-in non-destructive unbuffered I/O engine. Place Microsoft diskspd.exe in PATH or Settings to use DiskSpd.",
                Succeeded = phases.Count > 0,
                ErrorMessage = phases.Count == 0 ? "Benchmark produced no valid measurements." : null
            };
        }
        catch (OperationCanceledException)
        {
            return FailedResult(request, "Benchmark cancelled by user. Temporary files cleaned up.");
        }
        catch (Exception ex)
        {
            return FailedResult(request, $"Benchmark failed: {ex.Message}");
        }
        finally
        {
            TryCleanupWorkDir(tempFilePath, workDir);
            progress?.Report(new("Complete", 100, "Temporary benchmark files safely removed."));
        }
    }

    private sealed record WorkloadSpec(
        string Name,
        string AccessPattern,
        int BlockSizeKb,
        int QueueDepth,
        int Threads,
        int DurationSeconds,
        bool IsRandom,
        bool IsWrite);

    private static List<WorkloadSpec> BuildWorkloadPlan(BenchmarkRequest request, int durationSec)
    {
        bool effectiveReadOnly = request.ReadOnlyMode || request.Preset == BenchmarkPreset.ThoroughReadOnly;

        var list = new List<WorkloadSpec>
        {
            new("Sequential 1M Read", "Sequential", 1024, 8, 1, durationSec, false, false)
        };

        if (!effectiveReadOnly)
            list.Add(new("Sequential 1M Write", "Sequential", 1024, 8, 1, durationSec, false, true));

        list.Add(new("Random 4K Q32T4 Read", "Random", 4, 32, 4, durationSec, true, false));

        if (!effectiveReadOnly)
            list.Add(new("Random 4K Q32T4 Write", "Random", 4, 32, 4, durationSec, true, true));

        if (request.Preset is BenchmarkPreset.Standard or BenchmarkPreset.ThoroughReadOnly)
            list.Add(new("Random 4K Q1T1 Read", "Random", 4, 1, 1, durationSec, true, false));

        return list;
    }

    private static async Task<BenchmarkPhaseResult?> RunDiskSpdPhaseAsync(
        string diskSpdExe,
        string filePath,
        WorkloadSpec spec,
        CancellationToken ct)
    {
        string patternFlag = spec.IsRandom ? "-r" : "-si";
        string writeFlag = spec.IsWrite ? "-w100" : "-w0";
        string args = $"-b{spec.BlockSizeKb}K -d{spec.DurationSeconds} -W1 -o{spec.QueueDepth} -t{spec.Threads} {patternFlag} {writeFlag} -Sh -L -Rxml \"{filePath}\"";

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
                xml, spec.Name, spec.AccessPattern, spec.BlockSizeKb, spec.QueueDepth, spec.Threads, spec.IsWrite);
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }

    private static async Task<BenchmarkPhaseResult> RunNativeSafePhaseAsync(
        string filePath,
        long fileSizeBytes,
        WorkloadSpec spec,
        CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            int blockSize = spec.BlockSizeKb * 1024;
            long maxBlocks = Math.Max(1, fileSizeBytes / blockSize);
            int threadCount = Math.Clamp(spec.Threads, 1, 4);

            long totalOps = 0;
            long totalBytes = 0;
            var latencySamples = new List<double>(4096);
            object latLock = new();

            var swTotal = Stopwatch.StartNew();
            var durationMs = spec.DurationSeconds * 1000L;

            Parallel.For(0, threadCount, tIdx =>
            {
                var buffer = new byte[blockSize];
                if (spec.IsWrite)
                    RandomNumberGenerator.Fill(buffer);

                var rng = new Random(unchecked(Environment.TickCount * 31 + tIdx));
                var access = spec.IsWrite ? FileAccess.Write : FileAccess.Read;
                var options = spec.IsWrite
                    ? FileOptions.WriteThrough | FileOptions.RandomAccess
                    : (spec.IsRandom ? FileOptions.RandomAccess : FileOptions.SequentialScan);

                using var handle = File.OpenHandle(filePath, FileMode.Open, access, FileShare.ReadWrite, options);
                var localLatencies = new List<double>(512);
                long seqOffset = (tIdx * (fileSizeBytes / threadCount)) / blockSize * blockSize;
                long localOps = 0;
                long localBytes = 0;
                var opSw = new Stopwatch();

                while (swTotal.ElapsedMilliseconds < durationMs && !ct.IsCancellationRequested)
                {
                    long offset = spec.IsRandom
                        ? (long)rng.NextInt64(0, maxBlocks) * blockSize
                        : seqOffset;

                    if (!spec.IsRandom)
                    {
                        seqOffset += blockSize;
                        if (seqOffset + blockSize > fileSizeBytes)
                            seqOffset = 0;
                    }

                    opSw.Restart();
                    int transferred;
                    if (spec.IsWrite)
                    {
                        RandomAccess.Write(handle, buffer, offset);
                        transferred = blockSize;
                    }
                    else
                    {
                        transferred = RandomAccess.Read(handle, buffer, offset);
                    }
                    opSw.Stop();

                    if (transferred <= 0)
                        continue;

                    localOps++;
                    localBytes += transferred;
                    if (localLatencies.Count < 2000 && (localOps <= 500 || localOps % 8 == 0))
                        localLatencies.Add(opSw.Elapsed.TotalMilliseconds);
                }

                Interlocked.Add(ref totalOps, localOps);
                Interlocked.Add(ref totalBytes, localBytes);
                lock (latLock) latencySamples.AddRange(localLatencies);
            });

            swTotal.Stop();
            double elapsedSec = Math.Max(0.001, swTotal.Elapsed.TotalSeconds);
            double mbPerSec = (totalBytes / (1024.0 * 1024.0)) / elapsedSec;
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
                spec.QueueDepth,
                threadCount,
                Math.Round(mbPerSec, 2),
                Math.Round(iops, 1),
                avgLat,
                p50,
                p99,
                "Built-in Safe Direct I/O");
        }, ct);
    }

    private static async Task CreateScratchFileAsync(string path, long sizeBytes, CancellationToken ct)
    {
        const int chunkSize = 1024 * 1024;
        var chunk = new byte[chunkSize];
        // Non-zero pseudo-random incompressible pattern prevents SSD compression distortion
        RandomNumberGenerator.Fill(chunk);

        await using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, chunkSize, FileOptions.WriteThrough);
        long written = 0;
        while (written < sizeBytes)
        {
            ct.ThrowIfCancellationRequested();
            int toWrite = (int)Math.Min(chunkSize, sizeBytes - written);
            await fs.WriteAsync(chunk.AsMemory(0, toWrite), ct);
            written += toWrite;
        }

        await fs.FlushAsync(ct);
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
        ReadOnlyMode = request.ReadOnlyMode,
        Succeeded = false,
        ErrorMessage = message
    };
}
