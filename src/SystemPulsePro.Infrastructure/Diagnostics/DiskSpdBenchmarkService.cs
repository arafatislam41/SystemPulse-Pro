// Benchmark methodology aligned with official CrystalDiskMark v9.0.3 (https://github.com/hiyohiyo/CrystalDiskMark, MIT License)
// and official Microsoft DiskSpd (https://github.com/microsoft/diskspd, MIT License source).

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Suite;

namespace SystemPulsePro.Infrastructure.Diagnostics;

public sealed class DiskSpdBenchmarkService : IBenchmarkService
{
    public delegate IReadOnlyList<int>? PhysicalDiskNumbersResolver(string path);

    private const long MinimumHeadroomBytes = 1_073_741_824L; // 1 GiB mandatory free-space headroom
    private const FileOptions FileFlagNoBuffering = (FileOptions)0x20000000;
    private const uint FSCTL_SET_COMPRESSION = 0x0009C040;
    private const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const ushort COMPRESSION_FORMAT_NONE = 0x0000;
    private const int AlignmentBytes = 4096;

    private readonly ISmartDiagnosticsService? _smartDiagnostics;
    private readonly ISafetySupervisor? _safetySupervisor;
    private readonly Func<CancellationToken, Task<IReadOnlyList<StorageDriveInfo>>>? _driveInventoryProvider;
    private readonly PhysicalDiskNumbersResolver _physicalDiskResolver;
    private readonly Func<bool> _isElevatedProvider;

    public DiskSpdBenchmarkService()
        : this(null, null, null, null, null)
    {
    }

    public DiskSpdBenchmarkService(
        ISmartDiagnosticsService? smartDiagnostics,
        ISafetySupervisor? safetySupervisor,
        Func<CancellationToken, Task<IReadOnlyList<StorageDriveInfo>>>? driveInventoryProvider = null,
        PhysicalDiskNumbersResolver? physicalDiskResolver = null,
        Func<bool>? isElevatedProvider = null)
    {
        _smartDiagnostics = smartDiagnostics;
        _safetySupervisor = safetySupervisor;
        _driveInventoryProvider = driveInventoryProvider;
        _physicalDiskResolver = physicalDiskResolver ?? ResolvePhysicalDiskNumbersForPath;
        _isElevatedProvider = isElevatedProvider ?? IsCurrentProcessElevated;
    }

    public string? ResolveDiskSpdPath(string? configuredPath)
    {
        bool elevated = _isElevatedProvider();

        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return IsSafeTrustedToolExecutable(configuredPath, "diskspd.exe", elevated)
                ? Path.GetFullPath(configuredPath.Trim())
                : null;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "tools", "diskspd", "amd64", "diskspd.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "diskspd", "diskspd.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "diskspd.exe")
        };
        if (!string.IsNullOrWhiteSpace(programFiles))
            candidates.Add(Path.Combine(programFiles, "DiskSpd", "diskspd.exe"));

        // Never probe world-creatable C:\Tools\DiskSpd or untrusted %PATH% when running elevated (AUD-006)
        if (!elevated)
        {
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                candidates.Add(Path.Combine(dir, "diskspd.exe"));
            }
        }

        return candidates.FirstOrDefault(c => IsSafeTrustedToolExecutable(c, "diskspd.exe", elevated));
    }

    internal static bool IsSafeTrustedToolExecutable(string? rawPath, string expectedFileName, bool requireElevatedTrust)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string trimmed = rawPath.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            return false; // Reject UNC and \\?\ / \\.\ paths

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch
        {
            return false;
        }

        if (!string.Equals(Path.GetFileName(fullPath), expectedFileName, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!File.Exists(fullPath))
            return false;

        try
        {
            var attrs = File.GetAttributes(fullPath);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                return false;

            // Reject reparse points on any ancestor directory
            string? dir = Path.GetDirectoryName(fullPath);
            while (!string.IsNullOrWhiteSpace(dir))
            {
                string? parent = Path.GetDirectoryName(dir);
                if (parent is null) break; // stop at drive root
                if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    return false;
                dir = parent;
            }

            if (requireElevatedTrust)
            {
                string appDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
                string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                bool inAppDir = fullPath.StartsWith(appDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                bool inProgFiles = !string.IsNullOrWhiteSpace(progFiles) &&
                    fullPath.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(progFiles)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

                if (!inAppDir && !inProgFiles)
                    return false;
            }
        }
        catch
        {
            return false;
        }

        return true;
    }

    public async Task<BenchmarkRunResult> RunBenchmarkAsync(
        BenchmarkRequest request,
        string? configuredDiskSpdPath,
        IProgress<BenchmarkProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        bool effectiveReadOnly = CrystalDiskMarkMethodology.IsEffectiveReadOnly(request);

        // 1. Strict non-destructive path validation (reject raw devices, UNC, and \\?\ prefixes)
        var targetRoot = string.IsNullOrWhiteSpace(request.CustomDirectory)
            ? request.TargetDriveRoot
            : request.CustomDirectory;

        if (string.IsNullOrWhiteSpace(targetRoot) ||
            targetRoot.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase) ||
            targetRoot.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase) ||
            targetRoot.StartsWith(@"\\", StringComparison.Ordinal) ||
            targetRoot.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase))
        {
            return FailedResult(request, "Raw physical device, UNC, and extended device paths are permanently disabled for data safety. Select a mounted local filesystem drive or folder.");
        }

        // 2. Strict Read-Only consent gate: NEVER silently create or write scratch files in Read-Only Mode
        var roCheck = CrystalDiskMarkMethodology.ValidateReadOnlySafety(request);
        if (!roCheck.IsAllowed)
        {
            return FailedResult(request, roCheck.BlockReason ?? "Read-Only Mode requires an existing file or explicit scratch-file creation consent.");
        }

        // Reject unsafe prefixes on ExistingReadOnlyFilePath too (AUD-001)
        if (roCheck.UsesExistingFile)
        {
            string rawRoPath = request.ExistingReadOnlyFilePath!.Trim();
            if (rawRoPath.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase) ||
                rawRoPath.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase) ||
                rawRoPath.StartsWith(@"\\", StringComparison.Ordinal) ||
                rawRoPath.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase))
            {
                return FailedResult(request, "Raw device, UNC, and extended device paths are blocked for Read-Only benchmark files.");
            }
        }

        // 3. Centralized Physical-Disk Safety Guard (AUD-001):
        // Resolve the ACTUAL I/O target path (ExistingReadOnlyFilePath if used, else CustomDirectory/TargetDriveRoot)
        // to its underlying PhysicalDriveN extent(s) via GetFinalPathNameByHandleW + IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS.
        string effectiveIoTargetPath = roCheck.UsesExistingFile
            ? Path.GetFullPath(request.ExistingReadOnlyFilePath!.Trim())
            : Path.GetFullPath(targetRoot.Trim());

        if (_driveInventoryProvider is not null || _smartDiagnostics is not null)
        {
            IReadOnlyList<StorageDriveInfo> liveDrives;
            try
            {
                liveDrives = _driveInventoryProvider is not null
                    ? await _driveInventoryProvider(cancellationToken).ConfigureAwait(false)
                    : await _smartDiagnostics!.ProbeDrivesAsync(null, avoidWakingIdleHdds: true, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                liveDrives = [];
            }

            var physicalDiskNums = _physicalDiskResolver(effectiveIoTargetPath);
            var physicalSafety = DriveBenchmarkSafetyPolicy.EvaluateByPhysicalDiskNumbers(
                effectiveIoTargetPath, physicalDiskNums, liveDrives);
            if (!physicalSafety.IsSafeToBenchmark && (physicalSafety.IsHardBlockedCritical || !request.AllowUnhealthyDriveOverride))
            {
                return FailedResult(request, physicalSafety.SummaryMessage);
            }
        }
        else if (request.TargetPhysicalDrive is not null)
        {
            var safety = DriveBenchmarkSafetyPolicy.EvaluateDrive(request.TargetPhysicalDrive, effectiveIoTargetPath);
            if (!safety.IsSafeToBenchmark && (safety.IsHardBlockedCritical || !request.AllowUnhealthyDriveOverride))
            {
                return FailedResult(request, safety.SummaryMessage);
            }
        }

        // 4. Centralized Safety Supervisor mutual exclusion (AUD-010)
        IDisposable? exclusiveLease = null;
        if (_safetySupervisor is not null)
        {
            exclusiveLease = _safetySupervisor.TryAcquireExclusiveWorkload(DiagnosticToolKind.DiskBenchmark, out var blockReason);
            if (exclusiveLease is null)
            {
                return FailedResult(request, blockReason ?? "Another intensive benchmark or stress test is already running. Stop it before starting Disk Benchmark.");
            }
        }

        try
        {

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
        finally
        {
            exclusiveLease?.Dispose();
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

        using var job = new Win32JobObject();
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

        job.TryAssignProcess(proc);

        try
        {
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            var xml = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            return DiskSpdXmlParser.ParsePhaseResult(
                xml, spec.Name, spec.AccessPattern, spec.BlockSizeKb, spec.QueueDepth, spec.Threads, spec.IsWrite, useDecimalMegabytes);
        }
        catch
        {
            job.TerminateAll(1);
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        finally
        {
            job.TerminateAll(0);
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
        int queueDepth = Math.Clamp(spec.QueueDepth, 1, 64);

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
                var localLatencies = new List<double>(1500);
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
                        return Random.Shared.NextInt64(0, maxBlocks) * blockSize;

                    if (threadCount > 1)
                    {
                        long b = Interlocked.Increment(ref sharedSeqBlock) - 1;
                        return (b % maxBlocks) * blockSize;
                    }

                    long cur = Interlocked.Increment(ref localSeqBlock) - 1;
                    return (cur % maxBlocks) * blockSize;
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

                        double latMs = opSw.Elapsed.TotalMilliseconds;
                        lock (localLatencies)
                        {
                            if (localLatencies.Count < 1500)
                            {
                                localLatencies.Add(latMs);
                            }
                            else
                            {
                                // Reservoir sampling across entire benchmark duration (AUD-018)
                                long replaceIdx = Random.Shared.NextInt64(0, opsNow);
                                if (replaceIdx < 1500)
                                    localLatencies[(int)replaceIdx] = latMs;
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

    /// <summary>
    /// Dynamically resolves any local file or directory path (including subst aliases, NTFS junctions,
    /// symlinks, and volume mount points) to its underlying Windows PhysicalDriveN index(es) via
    /// GetFinalPathNameByHandleW + IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS (AUD-001).
    /// </summary>
    public static IReadOnlyList<int>? ResolvePhysicalDiskNumbersForPath(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            string probePath = Path.GetFullPath(path.Trim());
            while (!File.Exists(probePath) && !Directory.Exists(probePath))
            {
                string? parent = Path.GetDirectoryName(probePath);
                if (string.IsNullOrWhiteSpace(parent) || parent == probePath)
                    break;
                probePath = parent;
            }

            string? volumeDevicePath = null;
            using (var targetHandle = CreateFileW(
                probePath,
                0,
                FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero,
                FileMode.Open,
                FILE_FLAG_BACKUP_SEMANTICS,
                IntPtr.Zero))
            {
                if (!targetHandle.IsInvalid)
                {
                    var sb = new StringBuilder(1024);
                    // VOLUME_NAME_GUID = 0x1 returns \\?\Volume{guid}\...
                    uint len = GetFinalPathNameByHandleW(targetHandle, sb, (uint)sb.Capacity, 0x1);
                    if (len > 0 && len < sb.Capacity)
                    {
                        string guidPath = sb.ToString();
                        int braceEnd = guidPath.IndexOf('}');
                        if (guidPath.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) && braceEnd > 0)
                        {
                            volumeDevicePath = guidPath[..(braceEnd + 1)];
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(volumeDevicePath))
            {
                string? root = Path.GetPathRoot(probePath);
                if (!string.IsNullOrWhiteSpace(root) && root.Length >= 2 && root[1] == ':')
                    volumeDevicePath = $@"\\.\{char.ToUpperInvariant(root[0])}:";
            }

            if (string.IsNullOrWhiteSpace(volumeDevicePath))
                return null;

            using var volHandle = CreateFileW(
                volumeDevicePath,
                0,
                FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero,
                FileMode.Open,
                0,
                IntPtr.Zero);
            if (volHandle.IsInvalid)
                return null;

            byte[] buffer = new byte[4096];
            if (!DeviceIoControlBytes(volHandle, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, IntPtr.Zero, 0, buffer, (uint)buffer.Length, out uint bytesReturned, IntPtr.Zero) ||
                bytesReturned < 8)
            {
                return null;
            }

            int count = BitConverter.ToInt32(buffer, 0);
            if (count <= 0)
                return null;

            // VOLUME_DISK_EXTENTS: uint NumberOfDiskExtents (offset 0), 4 bytes padding on 64-bit, then DISK_EXTENT[]:
            // DISK_EXTENT (24 bytes): uint DiskNumber (0), 4-byte pad, long StartingOffset (8), long ExtentLength (16)
            var result = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                int offset = 8 + (i * 24);
                if (offset + 4 <= bytesReturned)
                {
                    int diskNumber = BitConverter.ToInt32(buffer, offset);
                    if (diskNumber >= 0 && !result.Contains(diskNumber))
                        result.Add(diskNumber);
                }
            }

            return result.Count > 0 ? result : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsCurrentProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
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

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControlBytes(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        [Out] byte[] lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        FileShare dwShareMode,
        IntPtr lpSecurityAttributes,
        FileMode dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        StringBuilder lpszFilePath,
        uint cchFilePath,
        uint dwFlags);
}
