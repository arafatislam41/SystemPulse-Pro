using System.Diagnostics;
using System.Runtime.InteropServices;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace SystemPulsePro.Worker.Engines;

/// <summary>
/// Hardware DirectCompute 5.0 GPU VRAM Integrity Tester.
/// Reversed-write / rotated-read address anti-cache pattern and atomic bit-level error + min/max
/// offset diagnostics are adapted from GpuZelenograd/memtest_vulkan (zlib License,
/// Copyright (c) 2022 galkinvv by GpuZelenograd, commit fd9ff59cde85cf11e25263e3f32d7adae0ba5e3b)
/// and ported to HLSL DirectCompute 5.0 with Walking Ones, Walking Zeros, Alternating,
/// Deterministic Seeded PRNG, and Address-Dependent patterns across NVIDIA, AMD, and Intel GPUs.
/// </summary>
internal static class VramTesterEngine
{
    private const string VramTestHlsl = """
        cbuffer TestParams : register(b0) {
            uint ElementCount;   // number of uint4 elements in buffer
            uint PatternMode;    // 0=Walking1s, 1=Walking0s, 2=Alternating, 3=SeededRandom, 4=AddressRotated(memtest_vulkan)
            uint SeedParam;      // deterministic seed / bit shift / iter salt
            uint InjectFault;    // 1 = emulate single-bit VRAM fault at deterministic offset for self-test
        };

        // Error telemetry layout (adapted from memtest_vulkan IOBuf):
        // [0] totalErrorWords
        // [1] minErrorWordIndex (init 0xFFFFFFFF)
        // [2] maxErrorWordIndex (init 0)
        // [3] firstErrorWordIndex
        // [4] firstExpectedWord
        // [5] firstActualWord
        // [6] errorBitOrMask
        RWStructuredBuffer<uint4> TestBuf : register(u0);
        RWStructuredBuffer<uint> ErrBuf : register(u1);

        uint4 ComputeExpected(uint idx, uint mode, uint param) {
            if (mode == 0u) {
                // Walking Ones
                uint b = (param + (idx & 31u)) & 31u;
                return uint4(1u << b, 1u << ((b + 8u) & 31u), 1u << ((b + 16u) & 31u), 1u << ((b + 24u) & 31u));
            }
            if (mode == 1u) {
                // Walking Zeros
                uint b = (param + (idx & 31u)) & 31u;
                return ~uint4(1u << b, 1u << ((b + 8u) & 31u), 1u << ((b + 16u) & 31u), 1u << ((b + 24u) & 31u));
            }
            if (mode == 2u) {
                // Alternating 0xAA / 0x55
                return ((idx + param) & 1u) == 0u
                    ? uint4(0xAAAAAAAAu, 0x55555555u, 0xAAAAAAAAu, 0x55555555u)
                    : uint4(0x55555555u, 0xAAAAAAAAu, 0x55555555u, 0xAAAAAAAAu);
            }
            if (mode == 3u) {
                // Deterministic Seeded PRNG (PCG-like hash)
                uint baseS = idx * 747796405u + param * 2891336453u + 1u;
                uint w0 = ((baseS >> ((baseS >> 28u) + 4u)) ^ baseS) * 277803737u;
                uint w1 = w0 ^ 0x9E3779B9u;
                uint w2 = (w1 * 1664525u + 1013904223u);
                uint w3 = (w2 ^ (w0 >> 7u));
                return uint4(w0, w1, w2, w3);
            }
            // Mode 4: memtest_vulkan address-rotated pattern (zlib License, GpuZelenograd)
            uint e = idx * 4u + param;
            uint4 addrs = uint4(e + 1u, e + 2u, e + 3u, e + 4u);
            uint4 shifts = addrs % 31u;
            return (addrs << shifts) | (addrs >> (32u - shifts));
        }

        [numthreads(256, 1, 1)]
        void CSWrite(uint3 dtid : SV_DispatchThreadID) {
            uint linearIdx = dtid.x + dtid.y * 65536u;
            if (linearIdx >= ElementCount) return;

            // Reverse write index order relative to read order (memtest_vulkan methodology)
            uint targetIdx = ElementCount - 1u - linearIdx;
            uint4 val = ComputeExpected(targetIdx, PatternMode, SeedParam);
            if (InjectFault != 0u && targetIdx == 0xADBAu) {
                val.y ^= 0x00400000u; // Deterministic emulated bit-flip matching memtest_vulkan test offset
            }
            TestBuf[targetIdx] = val;
        }

        [numthreads(256, 1, 1)]
        void CSReadVerify(uint3 dtid : SV_DispatchThreadID) {
            uint linearIdx = dtid.x + dtid.y * 65536u;
            if (linearIdx >= ElementCount) return;

            // Rotated read offset within 8192-element window (memtest_vulkan methodology)
            uint gran = 8192u;
            uint baseBlock = (linearIdx / gran) * gran;
            uint rem = ElementCount - baseBlock;
            uint span = min(gran, rem);
            uint effectiveIdx = (span == gran)
                ? baseBlock + ((11u * (linearIdx - baseBlock) + SeedParam * 13u + 7u * (linearIdx / gran)) % gran)
                : linearIdx;

            uint4 actual = TestBuf[effectiveIdx];
            uint4 expected = ComputeExpected(effectiveIdx, PatternMode, SeedParam);

            if (any(actual != expected)) {
                [unroll]
                for (uint lane = 0u; lane < 4u; lane++) {
                    uint a = actual[lane];
                    uint e = expected[lane];
                    uint diff = a ^ e;
                    if (diff != 0u) {
                        uint wordAddr = effectiveIdx * 4u + lane;
                        uint prevCount;
                        InterlockedAdd(ErrBuf[0], 1u, prevCount);
                        InterlockedMin(ErrBuf[1], wordAddr);
                        InterlockedMax(ErrBuf[2], wordAddr);
                        InterlockedOr(ErrBuf[6], diff);
                        if (prevCount == 0u) {
                            ErrBuf[3] = wordAddr;
                            ErrBuf[4] = e;
                            ErrBuf[5] = a;
                        }
                    }
                }
            }
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct TestParams
    {
        public uint ElementCount;
        public uint PatternMode;
        public uint SeedParam;
        public uint InjectFault;
    }

    public static DiagnosticRunRecord Run(VramTestRequest request, CancellationToken ct)
    {
        var swTotal = Stopwatch.StartNew();
        int durationSec = Math.Clamp(request.DurationSeconds <= 0 ? 45 : request.DurationSeconds, 5, 600);
        int maxPasses = Math.Clamp(request.MaxPasses <= 0 ? 2 : request.MaxPasses, 1, 50);

        var (device, ctx, featureLevel, gpu) = GpuDirect3D11Engine.CreateDeviceForAdapter(request.AdapterIndex);
        using (device)
        using (ctx)
        {
            // Enforce strict safe D3D11 VRAM chunking (max 256 MiB per individual StructuredBuffer for compatibility)
            long safeMaxVramMb = gpu.DedicatedVideoMemoryMb > 0
                ? Math.Max(64, Math.Min((long)(gpu.DedicatedVideoMemoryMb * 0.70), gpu.DedicatedVideoMemoryMb - 512))
                : 256;
            long targetAllocMb = Math.Clamp(request.AllocationMb <= 0 ? 512 : request.AllocationMb, 64, safeMaxVramMb);

            // Split allocation into 128 MiB D3D11 GPU-local chunks so drivers allocate contiguous VRAM cleanly
            const long chunkMb = 128;
            var chunks = new List<(ID3D11Buffer Buf, ID3D11UnorderedAccessView Uav, uint ElemCount, long BaseByteOffset)>();
            long allocatedMb = 0;

            var writeBc = GpuDirect3D11Engine.CompileHlsl(VramTestHlsl, "CSWrite", "cs_5_0");
            var readBc = GpuDirect3D11Engine.CompileHlsl(VramTestHlsl, "CSReadVerify", "cs_5_0");
            using var csWrite = device.CreateComputeShader(writeBc.Span);
            using var csRead = device.CreateComputeShader(readBc.Span);

            using var errBuf = device.CreateBuffer(new BufferDescription(32, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
            using var errStage = device.CreateBuffer(new BufferDescription(32, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            using var errUav = device.CreateUnorderedAccessView(errBuf, new UnorderedAccessViewDescription(errBuf, Format.Unknown, 0, 8));
            using var cb = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<TestParams>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

            var errorSamples = new List<string>();
            long totalErrors = 0;
            long totalIterations = 0;
            long totalBytesVerified = 0;
            bool deviceLost = false;

            try
            {
                WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                    DiagnosticToolKind.VramTester, 3, "Allocating VRAM",
                    $"Allocating {targetAllocMb:N0} MiB device-local VRAM on {gpu.Name}..."));

                while (allocatedMb < targetAllocMb)
                {
                    long thisMb = Math.Min(chunkMb, targetAllocMb - allocatedMb);
                    uint bytes = (uint)(thisMb * 1024L * 1024L);
                    uint elemCount = bytes / 16u;
                    try
                    {
                        var buf = device.CreateBuffer(new BufferDescription(bytes, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16));
                        var uav = device.CreateUnorderedAccessView(buf, new UnorderedAccessViewDescription(buf, Format.Unknown, 0, elemCount));
                        chunks.Add((buf, uav, elemCount, allocatedMb * 1024L * 1024L));
                        allocatedMb += thisMb;
                    }
                    catch
                    {
                        // Stop allocating additional chunks if driver declines larger contiguous VRAM allocation
                        break;
                    }
                }

                if (chunks.Count == 0)
                    throw new InvalidOperationException($"Unable to allocate at least 64 MiB of testable VRAM on {gpu.Name}.");

                var patternModes = ExpandPatternModes(request.Pattern);
                int totalSteps = maxPasses * patternModes.Count;
                int completedSteps = 0;

                for (int pass = 1; pass <= maxPasses && swTotal.Elapsed.TotalSeconds < durationSec && !ct.IsCancellationRequested; pass++)
                {
                    foreach (var (modeId, modeName) in patternModes)
                    {
                        if (swTotal.Elapsed.TotalSeconds >= durationSec || ct.IsCancellationRequested)
                            break;

                        double pct = Math.Clamp(5.0 + (completedSteps / (double)Math.Max(1, totalSteps)) * 92.0, 5, 98);
                        WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                            DiagnosticToolKind.VramTester,
                            pct,
                            $"Pass {pass}/{maxPasses} · {modeName}",
                            $"Testing {allocatedMb:N0} MiB VRAM on {gpu.Name} · {totalErrors} error(s)",
                            totalIterations,
                            totalErrors,
                            allocatedMb,
                            "MiB",
                            totalErrors,
                            "errors"));

                        for (int cIdx = 0; cIdx < chunks.Count && !ct.IsCancellationRequested; cIdx++)
                        {
                            var (_, uav, elemCount, baseByteOffset) = chunks[cIdx];
                            uint seed = request.DeterministicSeed ^ (uint)(pass * 0x100107 + cIdx * 0x81 + modeId * 17);
                            uint inject = (request.InjectSimulatedErrorForTest && pass == 1 && completedSteps == 0 && cIdx == 0) ? 1u : 0u;

                            // Dispatch 2D grid (width = 256 groups = 65536 elements/row)
                            uint totalGroups = (elemCount + 255u) / 256u;
                            uint gx = Math.Min(256u, totalGroups);
                            uint gy = (totalGroups + gx - 1u) / gx;

                            // 1. Clear error summary buffer: count=0, minIdx=0xFFFFFFFF, maxIdx=0
                            var initErr = new uint[] { 0u, 0xFFFFFFFFu, 0u, 0u, 0u, 0u, 0u, 0u };
                            ctx.UpdateSubresource(initErr, errBuf);

                            // 2. Write pass (reverse order)
                            ctx.CSSetShader(csWrite);
                            ctx.CSSetUnorderedAccessViews(0, [uav, errUav]);
                            ctx.CSSetConstantBuffer(0, cb);
                            GpuDirect3D11Engine.UpdateConstantBuffer(ctx, cb, new TestParams { ElementCount = elemCount, PatternMode = modeId, SeedParam = seed, InjectFault = inject });
                            ctx.Dispatch(gx, gy, 1);
                            GpuDirect3D11Engine.WaitForGpuIdle(device, ctx);

                            // 3. Read & Verify pass (rotated address order)
                            ctx.CSSetShader(csRead);
                            ctx.Dispatch(gx, gy, 1);
                            ctx.CopyResource(errStage, errBuf);
                            GpuDirect3D11Engine.WaitForGpuIdle(device, ctx);

                            // 4. Readback error summary & exact affected offsets
                            var errSummary = new uint[8];
                            var map = ctx.Map(errStage, 0, MapMode.Read);
                            try
                            {
                                unsafe { new ReadOnlySpan<uint>((void*)map.DataPointer, 8).CopyTo(errSummary); }
                            }
                            finally { ctx.Unmap(errStage, 0); }

                            uint errWords = errSummary[0];
                            if (errWords > 0)
                            {
                                totalErrors += errWords;
                                long firstByteOffset = baseByteOffset + (long)errSummary[3] * 4L;
                                long minByteOffset = baseByteOffset + (long)errSummary[1] * 4L;
                                long maxByteOffset = baseByteOffset + (long)errSummary[2] * 4L;
                                if (errorSamples.Count < 20)
                                {
                                    errorSamples.Add($"Pass {pass} [{modeName}] Chunk #{cIdx}: {errWords} faulty DWORD(s), byte offsets 0x{minByteOffset:X}..0x{maxByteOffset:X} | first @ +0x{firstByteOffset:X}: expected 0x{errSummary[4]:X8}, actual 0x{errSummary[5]:X8}, bitmask 0x{errSummary[6]:X8}");
                                }
                            }

                            totalBytesVerified += (long)elemCount * 16L;
                        }

                        totalIterations++;
                        completedSteps++;
                    }
                }
            }
            catch (GpuDeviceLostException ex)
            {
                deviceLost = true;
                errorSamples.Add(ex.Message);
                WorkerIpc.EmitError(ex.Message, deviceLost: true);
            }
            finally
            {
                ctx.CSSetUnorderedAccessViews(0, [null!, null!]);
                foreach (var (buf, uav, _, _) in chunks)
                {
                    try { uav.Dispose(); } catch { }
                    try { buf.Dispose(); } catch { }
                }
            }

            swTotal.Stop();
            double verifiedGb = totalBytesVerified / 1e9;
            double bwGbSec = (verifiedGb * 2.0) / Math.Max(0.1, swTotal.Elapsed.TotalSeconds); // write + readback verify

            var metrics = new List<DiagnosticMetricItem>
            {
                new("Target GPU", gpu.Name, gpu.VendorName, "Hardware"),
                new("Allocated User-Mode VRAM", $"{allocatedMb:N0}", $"MiB (of {gpu.DedicatedVideoMemoryMb:N0} MiB total)", "Configuration"),
                new("Completed Pattern Iterations", $"{totalIterations}", "iterations", "Coverage"),
                new("Total VRAM Data Verified", $"{verifiedGb:F2}", "GB", "Coverage"),
                new("Effective Verify Bandwidth", $"{bwGbSec:F1}", "GB/s", "Performance"),
                new("Detected VRAM Bit Errors", $"{totalErrors}", "errors", "Integrity"),
                new("DXGI Device Reset / TDR", deviceLost ? "DETECTED" : "None", "", "Integrity")
            };

            var state = deviceLost || totalErrors > 0
                ? DiagnosticRunState.AbortedBySafety
                : (ct.IsCancellationRequested ? DiagnosticRunState.Cancelled : DiagnosticRunState.Completed);

            WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                DiagnosticToolKind.VramTester, 100, "Finished",
                totalErrors == 0 && !deviceLost ? $"VRAM test passed ({allocatedMb:N0} MiB, 0 bit errors)." : $"VRAM test detected {totalErrors} error(s)!",
                totalIterations, totalErrors, Math.Round(bwGbSec, 1), "GB/s", totalErrors, "errors"));

            return new DiagnosticRunRecord
            {
                ToolKind = DiagnosticToolKind.VramTester,
                ToolDisplayName = "VRAM Integrity Tester",
                EngineName = "SystemPulse Pro DirectCompute VRAM Verifier",
                EngineVersion = AppIdentity.Version,
                UpstreamAttribution = "Reversed-write/rotated-read GPU memory testing and atomic bit/offset diagnostics adapted from GpuZelenograd/memtest_vulkan (zlib License, commit fd9ff59) + Walking 1s/0s/Alternating/Seeded PRNG in DirectCompute 5.0 HLSL.",
                ExecutedAtUtc = DateTime.UtcNow,
                DurationSeconds = Math.Round(swTotal.Elapsed.TotalSeconds, 2),
                FinalState = state,
                CompletionReason = deviceLost
                    ? "Graphics device reset / TDR detected during VRAM test"
                    : (totalErrors > 0 ? $"Detected {totalErrors} VRAM bit error(s)" : (ct.IsCancellationRequested ? "Stopped by user or safety supervisor (VRAM freed)" : $"Passed {totalIterations} pattern iteration(s) with 0 errors")),
                HardwareSummary = $"{gpu.Name} ({gpu.VendorName}, {gpu.DedicatedVideoMemoryMb:N0} MiB VRAM, {featureLevel})",
                ParametersSummary = $"Adapter={gpu.AdapterIndex}, Allocated={allocatedMb} MiB, Pattern={request.Pattern}, MaxPasses={maxPasses}, Seed=0x{request.DeterministicSeed:X8}",
                PrimaryScoreLabel = "Verified VRAM Bandwidth",
                PrimaryScoreValue = Math.Round(bwGbSec, 1),
                PrimaryScoreUnit = "GB/s",
                ErrorsDetected = totalErrors,
                DeviceResetDetected = deviceLost,
                ErrorSamples = errorSamples,
                Metrics = metrics,
                Notes = "User-mode VRAM testing reserves desktop/OS framebuffer headroom and verifies allocated Direct3D 11 buffers. Because the OS compositor, display driver, and other active apps own physical VRAM regions, user-mode testing cannot guarantee 100% physical VRAM chip coverage."
            };
        }
    }

    private static List<(uint ModeId, string Label)> ExpandPatternModes(MemoryTestPattern pattern) => pattern switch
    {
        MemoryTestPattern.WalkingOnes => [(0u, "Walking Ones")],
        MemoryTestPattern.WalkingZeros => [(1u, "Walking Zeros")],
        MemoryTestPattern.Alternating => [(2u, "Alternating 0xAA/0x55")],
        MemoryTestPattern.SeededRandom => [(3u, "Seeded Deterministic PRNG")],
        MemoryTestPattern.AddressDependent => [(4u, "Address-Rotated (memtest_vulkan)")],
        _ =>
        [
            (4u, "Address-Rotated (memtest_vulkan)"),
            (0u, "Walking Ones"),
            (1u, "Walking Zeros"),
            (2u, "Alternating 0xAA/0x55"),
            (3u, "Seeded Deterministic PRNG")
        ]
    };
}
