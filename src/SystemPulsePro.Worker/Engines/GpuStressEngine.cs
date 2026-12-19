using System.Diagnostics;
using System.Runtime.InteropServices;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace SystemPulsePro.Worker.Engines;

/// <summary>
/// Controlled Hardware GPU Stability Stress Engine.
/// Matrix-multiply (SGEMM) + atomic epsilon error-comparison stability methodology adapted from
/// wilicc/gpu-burn (BSD 2-Clause License, Copyright (c) 2016-2020 Ville Timonen, commit 0d19c94dcb2e9b6858b7586a4c327674cd67113b)
/// and ported from CUDA to vendor-neutral DirectCompute 5.0 HLSL so it runs natively across
/// NVIDIA, AMD, and Intel GPUs on Windows 10/11 with DXGI DEVICE_REMOVED / TDR detection.
/// Never alters GPU fan curves, power limits, firmware, or overclocking settings.
/// </summary>
internal static class GpuStressEngine
{
    private const string SgemmHlsl = """
        cbuffer MatrixParams : register(b0) {
            uint Dim;
            uint SliceOffset;
            uint InjectFault;
            uint Iteration;
        };
        StructuredBuffer<float> MatA : register(t0);
        StructuredBuffer<float> MatB : register(t1);
        RWStructuredBuffer<float> MatC : register(u0);

        groupshared float tileA[16][16];
        groupshared float tileB[16][16];

        [numthreads(16, 16, 1)]
        void CSMain(uint3 dtid : SV_DispatchThreadID, uint3 gtid : SV_GroupThreadID) {
            uint row = dtid.y;
            uint col = dtid.x;
            float sum = 0.0;
            uint numTiles = Dim / 16u;

            for (uint t = 0; t < numTiles; t++) {
                tileA[gtid.y][gtid.x] = MatA[row * Dim + (t * 16u + gtid.x)];
                tileB[gtid.y][gtid.x] = MatB[(t * 16u + gtid.y) * Dim + col];
                GroupMemoryBarrierWithGroupSync();

                [unroll]
                for (uint k = 0; k < 16u; k++) {
                    sum = mad(tileA[gtid.y][k], tileB[k][gtid.x], sum);
                }
                GroupMemoryBarrierWithGroupSync();
            }

            if (InjectFault != 0u && row == 7u && col == 11u) {
                sum += 0.25; // Deterministic self-test fault injection
            }
            MatC[SliceOffset + row * Dim + col] = sum;
        }
        """;

    // Adapted directly from wilicc/gpu-burn compare.cu (BSD-2-Clause, Copyright (c) 2016 Ville Timonen)
    private const string CompareHlsl = """
        cbuffer CompareParams : register(b0) {
            uint SliceElements;
            uint SliceCount;
            float Epsilon;
            uint Pad;
        };
        StructuredBuffer<float> MatC : register(t0);
        RWStructuredBuffer<uint> FaultyElems : register(u0);

        [numthreads(256, 1, 1)]
        void CSMain(uint3 dtid : SV_DispatchThreadID) {
            uint idx = dtid.x;
            if (idx >= SliceElements) return;

            float referenceVal = MatC[idx];
            uint myFaulty = 0u;
            if (isnan(referenceVal) || isinf(referenceVal)) {
                myFaulty++;
            }
            for (uint s = 1u; s < SliceCount; s++) {
                float candidate = MatC[idx + s * SliceElements];
                if (abs(referenceVal - candidate) > Epsilon || isnan(candidate) || isinf(candidate)) {
                    myFaulty++;
                }
            }
            if (myFaulty > 0u) {
                InterlockedAdd(FaultyElems[0], myFaulty);
            }
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct MatrixParams
    {
        public uint Dim;
        public uint SliceOffset;
        public uint InjectFault;
        public uint Iteration;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompareParams
    {
        public uint SliceElements;
        public uint SliceCount;
        public float Epsilon;
        public uint Pad;
    }

    public static DiagnosticRunRecord Run(GpuStressRequest request, CancellationToken ct)
    {
        var swTotal = Stopwatch.StartNew();
        int durationSec = Math.Clamp(request.DurationSeconds <= 0 ? 30 : request.DurationSeconds, 5, 600);
        int intensity = Math.Clamp(request.IntensityPercent <= 0 ? 85 : request.IntensityPercent, 10, 100);

        var (device, ctx, featureLevel, gpu) = GpuDirect3D11Engine.CreateDeviceForAdapter(request.AdapterIndex);
        using (device)
        using (ctx)
        {
            // 1024x1024 FP32 tiled SGEMM (~2.15 GFLOP per matrix multiply), 4 output slices (16 MiB total)
            const uint dim = 1024;
            const uint sliceElems = dim * dim;
            const uint sliceCount = 4;
            const double flopsPerMatrix = 2.0 * dim * dim * dim;

            var sgemmBc = GpuDirect3D11Engine.CompileHlsl(SgemmHlsl, "CSMain", "cs_5_0");
            var compareBc = GpuDirect3D11Engine.CompileHlsl(CompareHlsl, "CSMain", "cs_5_0");

            using var csSgemm = device.CreateComputeShader(sgemmBc.Span);
            using var csCompare = device.CreateComputeShader(compareBc.Span);

            // Deterministic input matrices A and B
            var matA = new float[sliceElems];
            var matB = new float[sliceElems];
            var rng = new Random(0x69B020);
            for (int i = 0; i < sliceElems; i++)
            {
                matA[i] = (float)(rng.NextDouble() * 2.0 - 1.0);
                matB[i] = (float)(rng.NextDouble() * 2.0 - 1.0);
            }

            using var bufA = device.CreateBuffer(matA, new BufferDescription(sliceElems * 4, BindFlags.ShaderResource, ResourceUsage.Immutable, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
            using var bufB = device.CreateBuffer(matB, new BufferDescription(sliceElems * 4, BindFlags.ShaderResource, ResourceUsage.Immutable, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
            using var bufC = device.CreateBuffer(new BufferDescription(sliceElems * sliceCount * 4, BindFlags.ShaderResource | BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
            using var bufFaults = device.CreateBuffer(new BufferDescription(16, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
            using var bufFaultsStage = device.CreateBuffer(new BufferDescription(16, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));

            using var srvA = device.CreateShaderResourceView(bufA, new ShaderResourceViewDescription(bufA, Format.Unknown, 0, sliceElems));
            using var srvB = device.CreateShaderResourceView(bufB, new ShaderResourceViewDescription(bufB, Format.Unknown, 0, sliceElems));
            using var srvC = device.CreateShaderResourceView(bufC, new ShaderResourceViewDescription(bufC, Format.Unknown, 0, sliceElems * sliceCount));
            using var uavC = device.CreateUnorderedAccessView(bufC, new UnorderedAccessViewDescription(bufC, Format.Unknown, 0, sliceElems * sliceCount));
            using var uavFaults = device.CreateUnorderedAccessView(bufFaults, new UnorderedAccessViewDescription(bufFaults, Format.Unknown, 0, 4));

            using var cbMatrix = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<MatrixParams>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
            using var cbCompare = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<CompareParams>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

            // Optional Direct3D 11 graphics pipeline for Combined / Direct3DRender stress modes (AUD-019)
            bool includeRenderPass = request.Workload is GpuWorkloadKind.Combined or GpuWorkloadKind.Direct3DRender;
            bool includeComputePass = request.Workload is GpuWorkloadKind.DirectCompute or GpuWorkloadKind.Combined;
            ID3D11Texture2D? rtTex = null;
            ID3D11RenderTargetView? rtv = null;
            ID3D11VertexShader? vsQuad = null;
            ID3D11PixelShader? psStress = null;
            long renderFrames = 0;

            if (includeRenderPass)
            {
                const string vsHlsl = """
                    struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
                    VSOut VSMain(uint vid : SV_VertexID) {
                        VSOut o;
                        float2 p = float2((vid << 1) & 2, vid & 2);
                        o.uv = p;
                        o.pos = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
                        return o;
                    }
                    """;
                const string psHlsl = """
                    struct PSIn { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
                    float4 PSMain(PSIn i) : SV_Target {
                        float2 z = i.uv * 2.0 - 1.0;
                        float acc = 0.0;
                        [unroll]
                        for (int k = 0; k < 24; k++) {
                            z = float2(z.x * z.x - z.y * z.y + i.uv.x, 2.0 * z.x * z.y + i.uv.y);
                            acc += dot(z, z) * 0.01;
                        }
                        return float4(saturate(acc), saturate(z.x), saturate(z.y), 1.0);
                    }
                    """;
                var vsBc = GpuDirect3D11Engine.CompileHlsl(vsHlsl, "VSMain", "vs_5_0");
                var psBc = GpuDirect3D11Engine.CompileHlsl(psHlsl, "PSMain", "ps_5_0");
                vsQuad = device.CreateVertexShader(vsBc.Span);
                psStress = device.CreatePixelShader(psBc.Span);
                rtTex = device.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, 1280, 720, 1, 1, BindFlags.RenderTarget));
                rtv = device.CreateRenderTargetView(rtTex);
            }

            uint groups2D = dim / 16u;
            uint compareGroups = (sliceElems + 255u) / 256u;

            long iterations = 0;
            long totalErrors = 0;
            bool deviceLost = false;
            var errorSamples = new List<string>();
            double avgGflops = 0;

            try
            {
                // Compute golden reference into Slice 0
                ctx.CSSetShader(csSgemm);
                ctx.CSSetShaderResources(0, [srvA, srvB]);
                ctx.CSSetUnorderedAccessView(0, uavC);
                ctx.CSSetConstantBuffer(0, cbMatrix);
                GpuDirect3D11Engine.UpdateConstantBuffer(ctx, cbMatrix, new MatrixParams { Dim = dim, SliceOffset = 0, InjectFault = 0, Iteration = 0 });
                ctx.Dispatch(groups2D, groups2D, 1);
                GpuDirect3D11Engine.WaitForGpuIdle(device, ctx);

                var iterSw = new Stopwatch();
                while (swTotal.Elapsed.TotalSeconds < durationSec && !ct.IsCancellationRequested)
                {
                    iterSw.Restart();

                    uint faults = 0;
                    if (includeComputePass)
                    {
                        // Compute stress slices 1 .. sliceCount-1
                        ctx.CSSetShader(csSgemm);
                        ctx.CSSetShaderResources(0, [srvA, srvB]);
                        ctx.CSSetUnorderedAccessView(0, uavC);
                        ctx.CSSetConstantBuffer(0, cbMatrix);

                        for (uint s = 1; s < sliceCount; s++)
                        {
                            uint inject = (request.InjectSimulatedErrorForTest && iterations == 1 && s == 1) ? 1u : 0u;
                            GpuDirect3D11Engine.UpdateConstantBuffer(ctx, cbMatrix, new MatrixParams
                            {
                                Dim = dim,
                                SliceOffset = s * sliceElems,
                                InjectFault = inject,
                                Iteration = (uint)iterations
                            });
                            ctx.Dispatch(groups2D, groups2D, 1);
                        }

                        // Clear atomic fault counter and run gpu-burn epsilon comparison kernel
                        ctx.CSSetUnorderedAccessView(0, null);
                        ctx.ClearUnorderedAccessView(uavFaults, new Vortice.Mathematics.Int4(0, 0, 0, 0));
                        ctx.CSSetShader(csCompare);
                        ctx.CSSetShaderResource(0, srvC);
                        ctx.CSSetUnorderedAccessView(0, uavFaults);
                        ctx.CSSetConstantBuffer(0, cbCompare);
                        GpuDirect3D11Engine.UpdateConstantBuffer(ctx, cbCompare, new CompareParams { SliceElements = sliceElems, SliceCount = sliceCount, Epsilon = 0.001f });
                        ctx.Dispatch(compareGroups, 1, 1);

                        // Readback fault count
                        ctx.CopyResource(bufFaultsStage, bufFaults);
                    }

                    if (includeRenderPass && rtv is not null && vsQuad is not null && psStress is not null)
                    {
                        ctx.OMSetRenderTargets(rtv);
                        ctx.RSSetViewport(new Vortice.Mathematics.Viewport(0, 0, 1280, 720, 0, 1));
                        ctx.IASetPrimitiveTopology(Vortice.Direct3D.PrimitiveTopology.TriangleList);
                        ctx.VSSetShader(vsQuad);
                        ctx.PSSetShader(psStress);
                        ctx.Draw(3, 0);
                        renderFrames++;
                    }

                    GpuDirect3D11Engine.WaitForGpuIdle(device, ctx);

                    if (includeComputePass)
                    {
                        var map = ctx.Map(bufFaultsStage, 0, MapMode.Read);
                        try { unsafe { faults = *(uint*)map.DataPointer; } }
                        finally { ctx.Unmap(bufFaultsStage, 0); }

                        ctx.CSSetShaderResource(0, null);
                        ctx.CSSetUnorderedAccessView(0, null);
                    }

                    iterSw.Stop();
                    iterations++;

                    double passGflops = (flopsPerMatrix * (sliceCount - 1)) / (Math.Max(1e-5, iterSw.Elapsed.TotalSeconds) * 1e9);
                    avgGflops = iterations == 1 ? passGflops : avgGflops * 0.8 + passGflops * 0.2;

                    if (faults > 0)
                    {
                        totalErrors += faults;
                        if (errorSamples.Count < 16)
                            errorSamples.Add($"Pass #{iterations}: {faults} FP32 SGEMM matrix element(s) exceeded 0.001 epsilon threshold vs golden reference.");
                    }

                    double pct = Math.Clamp(swTotal.Elapsed.TotalSeconds / durationSec * 100.0, 0, 99);
                    WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                        DiagnosticToolKind.GpuStressTest,
                        pct,
                        $"GPU SGEMM Stability ({gpu.Name})",
                        $"Pass #{iterations} · {avgGflops:F0} GFLOP/s · {totalErrors} error(s) · {swTotal.Elapsed.TotalSeconds:F0}/{durationSec} s",
                        iterations,
                        totalErrors,
                        Math.Round(avgGflops, 1),
                        "GFLOP/s",
                        totalErrors,
                        "errors"));

                    if (totalErrors > 0)
                        break;

                    // Intensity duty pacing
                    if (intensity < 100 && !ct.IsCancellationRequested)
                    {
                        double sleepMs = Math.Max(2.0, iterSw.Elapsed.TotalMilliseconds) * ((100.0 - intensity) / intensity);
                        Thread.Sleep(Math.Clamp((int)Math.Round(sleepMs), 2, 250));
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
                rtv?.Dispose();
                rtTex?.Dispose();
                vsQuad?.Dispose();
                psStress?.Dispose();
            }

            swTotal.Stop();
            var finalState = deviceLost || totalErrors > 0
                ? DiagnosticRunState.AbortedBySafety
                : (ct.IsCancellationRequested ? DiagnosticRunState.Cancelled : DiagnosticRunState.Completed);

            var metrics = new List<DiagnosticMetricItem>
            {
                new("Target GPU", gpu.Name, gpu.VendorName, "Hardware"),
                new("Sustained SGEMM Compute", $"{avgGflops:F1}", "GFLOP/s", "Performance"),
                new("Verified SGEMM Passes", $"{iterations:N0}", "passes", "Stability"),
                new("Calculation Mismatches", $"{totalErrors}", "errors", "Stability"),
                new("DXGI Device Reset / TDR", deviceLost ? "DETECTED" : "None", "", "Stability")
            };

            WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                DiagnosticToolKind.GpuStressTest, 100, "Finished",
                totalErrors == 0 && !deviceLost ? "GPU stress completed with 0 calculation errors and 0 TDR resets." : "GPU stress halted due to error or device reset.",
                iterations, totalErrors, Math.Round(avgGflops, 1), "GFLOP/s", totalErrors, "errors"));

            return new DiagnosticRunRecord
            {
                ToolKind = DiagnosticToolKind.GpuStressTest,
                ToolDisplayName = "GPU Stress Test",
                EngineName = "SystemPulse Pro DirectCompute GPU Stability Engine",
                EngineVersion = AppIdentity.Version,
                UpstreamAttribution = "Tiled FP32 SGEMM + atomic epsilon error-comparison methodology adapted from wilicc/gpu-burn (BSD 2-Clause, commit 0d19c94) and ported to vendor-neutral DirectCompute 5.0 HLSL.",
                ExecutedAtUtc = DateTime.UtcNow,
                DurationSeconds = Math.Round(swTotal.Elapsed.TotalSeconds, 2),
                FinalState = finalState,
                CompletionReason = deviceLost
                    ? "Graphics device reset / TDR detected"
                    : (totalErrors > 0 ? $"Detected {totalErrors} GPU computation mismatch(es)" : (ct.IsCancellationRequested ? "Stopped by user or safety supervisor" : "Passed with 0 computation errors")),
                HardwareSummary = $"{gpu.Name} ({gpu.VendorName}, {gpu.DedicatedVideoMemoryMb:N0} MiB VRAM, {featureLevel})",
                ParametersSummary = $"Adapter={gpu.AdapterIndex}, Profile={request.Profile}, Workload={request.Workload}, Intensity={intensity}%, Duration={durationSec}s",
                PrimaryScoreLabel = "Sustained Verified Compute",
                PrimaryScoreValue = Math.Round(avgGflops, 1),
                PrimaryScoreUnit = "GFLOP/s",
                ErrorsDetected = totalErrors,
                DeviceResetDetected = deviceLost,
                ErrorSamples = errorSamples,
                Metrics = metrics,
                Notes = "Read-only stability compute workload. Does not alter GPU fan curves, voltage/frequency curves, power limits, or firmware."
            };
        }
    }
}
