using System.Diagnostics;
using System.Runtime.InteropServices;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace SystemPulsePro.Worker.Engines;

/// <summary>
/// Hardware-accelerated Direct3D 11 &amp; DirectCompute GPU discovery and benchmark engine.
/// Works dynamically across NVIDIA, AMD, and Intel (integrated and discrete) GPUs via official
/// Windows Direct3D 11, DXGI, and D3DCompiler APIs using MIT-licensed Vortice.Windows bindings.
/// All HLSL rendering, texture sampling, compute, and VRAM bandwidth shaders are original MIT works.
/// </summary>
internal static class GpuDirect3D11Engine
{
    private const string RenderVertexShaderHlsl = """
        struct VSOut {
            float4 Pos : SV_POSITION;
            float2 Uv  : TEXCOORD0;
        };
        VSOut VSMain(uint id : SV_VertexID) {
            VSOut o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.Uv = uv;
            o.Pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            return o;
        }
        """;

    private const string RenderPixelShaderHlsl = """
        cbuffer FrameParams : register(b0) {
            float Time;
            float Aspect;
            uint FrameIndex;
            float Intensity;
        };
        Texture2D ProceduralTex : register(t0);
        SamplerState LinearWrap : register(s0);

        struct PSIn {
            float4 Pos : SV_POSITION;
            float2 Uv  : TEXCOORD0;
        };

        float4 PSMain(PSIn input) : SV_TARGET {
            float2 p = (input.Uv * 2.0 - 1.0) * float2(Aspect, 1.0);
            float3 ro = float3(sin(Time * 0.35) * 2.2, 0.4 + cos(Time * 0.25) * 0.3, -3.2);
            float3 rd = normalize(float3(p, 1.65));

            float3 col = float3(0.04, 0.07, 0.14);
            float t = 0.0;
            // Procedural 3D sphere + torus signed-distance marching + 4-tap texture shading
            [loop]
            for (int step = 0; step < 28; step++) {
                float3 pos = ro + rd * t;
                float3 q = pos - float3(sin(Time) * 0.5, cos(Time * 0.7) * 0.3, 0.0);
                float dSphere = length(q) - 0.95;
                float2 tor = float2(length(pos.xz) - 1.45, pos.y);
                float dTorus = length(tor) - 0.24;
                float d = min(dSphere, dTorus);
                if (d < 0.002) {
                    float3 n = normalize(pos);
                    float3 l = normalize(float3(0.6, 0.9, -0.5));
                    float diff = saturate(dot(n, l));
                    float spec = pow(saturate(dot(reflect(-l, n), -rd)), 24.0);
                    float2 texUv = input.Uv * 2.5 + float2(Time * 0.08, n.y * 0.35);
                    float3 texA = ProceduralTex.SampleLevel(LinearWrap, texUv, 0).rgb;
                    float3 texB = ProceduralTex.SampleLevel(LinearWrap, texUv * 1.9 - float2(0.13, 0.27), 0).rgb;
                    col = (texA * 0.65 + texB * 0.35) * (0.22 + diff * 0.85) + float3(0.9, 0.95, 1.0) * spec * 0.55;
                    break;
                }
                t += max(d * 0.85, 0.02);
                if (t > 12.0) break;
            }
            return float4(col, 1.0);
        }
        """;

    private const string ComputeFp32Hlsl = """
        cbuffer ComputeParams : register(b0) {
            uint Iterations;
            uint ElementCount;
            float SeedA;
            float SeedB;
        };
        RWStructuredBuffer<float4> OutBuf : register(u0);

        [numthreads(256, 1, 1)]
        void CSMain(uint3 dtid : SV_DispatchThreadID) {
            uint idx = dtid.x;
            if (idx >= ElementCount) return;

            float4 a = float4(SeedA + (idx & 255) * 0.0001, 1.0001, 0.9999, 1.0002);
            float4 b = float4(SeedB, 0.99997, 1.00003, 0.99995);
            float4 c = float4(0.00003, -0.00002, 0.00004, -0.00001);
            float4 d = a * 0.5 + b;

            [loop]
            for (uint i = 0; i < Iterations; i++) {
                // 8 float4 MADs per loop iteration = 8 * 4 * 2 = 64 FLOPs per iteration
                a = mad(a, b, c);
                d = mad(d, b, a * 0.00001);
                a = mad(a, 0.99999, c);
                d = mad(d, 0.99998, c);
                a = mad(a, b, d * 0.00001);
                d = mad(d, b, c);
                a = mad(a, 0.99999, c);
                d = mad(d, 0.99997, a * 0.00001);
            }
            OutBuf[idx] = a + d;
        }
        """;

    private const string VramBandwidthHlsl = """
        cbuffer BwParams : register(b0) {
            uint ElementCount;
            uint PassSeed;
            uint Pad0;
            uint Pad1;
        };
        StructuredBuffer<uint4> SrcBuf : register(t0);
        RWStructuredBuffer<uint4> DstBuf : register(u0);

        [numthreads(256, 1, 1)]
        void CSMain(uint3 dtid : SV_DispatchThreadID) {
            uint idx = dtid.x;
            if (idx >= ElementCount) return;
            uint4 v = SrcBuf[idx];
            DstBuf[idx] = v ^ uint4(PassSeed, PassSeed + 1u, PassSeed + 2u, PassSeed + 3u);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameParams
    {
        public float Time;
        public float Aspect;
        public uint FrameIndex;
        public float Intensity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComputeParams
    {
        public uint Iterations;
        public uint ElementCount;
        public float SeedA;
        public float SeedB;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BwParams
    {
        public uint ElementCount;
        public uint PassSeed;
        public uint Pad0;
        public uint Pad1;
    }

    public static IReadOnlyList<GpuAdapterDescriptor> DiscoverAdapters()
    {
        var list = new List<GpuAdapterDescriptor>();
        bool hasOpenCl = File.Exists(Path.Combine(Environment.SystemDirectory, "OpenCL.dll"));
        bool hasVulkan = File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"));

        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint idx = 0; factory.EnumAdapters1(idx, out var adapter).Success; idx++)
            {
                using (adapter)
                {
                    var desc = adapter.Description1;
                    bool isSoftware = (desc.Flags & AdapterFlags.Software) != 0 || desc.VendorId == 0x1414;
                    if (isSoftware) continue;

                    string vendor = desc.VendorId switch
                    {
                        0x10DE => "NVIDIA",
                        0x1002 or 0x1022 => "AMD",
                        0x8086 => "Intel",
                        0x5143 => "Qualcomm",
                        _ => $"Vendor 0x{desc.VendorId:X4}"
                    };

                    ulong dedicatedBytes = ((UIntPtr)desc.DedicatedVideoMemory).ToUInt64();
                    ulong sharedBytes = ((UIntPtr)desc.SharedSystemMemory).ToUInt64();
                    bool isIntegrated = (desc.VendorId == 0x8086 && dedicatedBytes < 512UL * 1024 * 1024) ||
                                        (dedicatedBytes < 512UL * 1024 * 1024 && sharedBytes > dedicatedBytes * 2);

                    string flStr = "Unknown";
                    bool cs5 = false;
                    try
                    {
                        var hr = D3D11.D3D11CreateDevice(
                            adapter,
                            DriverType.Unknown,
                            DeviceCreationFlags.None,
                            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1],
                            out var device,
                            out var fl,
                            out var ctx);
                        if (hr.Success && device is not null)
                        {
                            using (device)
                            using (ctx)
                            {
                                flStr = fl.ToString().Replace("Level_", "Direct3D ");
                                cs5 = fl >= FeatureLevel.Level_11_0;
                            }
                        }
                    }
                    catch { }

                    list.Add(new GpuAdapterDescriptor
                    {
                        AdapterIndex = list.Count,
                        Name = desc.Description.Trim(),
                        VendorId = desc.VendorId,
                        DeviceId = desc.DeviceId,
                        VendorName = vendor,
                        DedicatedVideoMemoryBytes = (long)dedicatedBytes,
                        SharedSystemMemoryBytes = (long)sharedBytes,
                        IsSoftwareAdapter = false,
                        IsIntegrated = isIntegrated,
                        Direct3DFeatureLevel = flStr,
                        SupportsDirectCompute5 = cs5,
                        SupportsOpenCl = hasOpenCl,
                        SupportsVulkan = hasVulkan
                    });
                }
            }
        }
        catch { }

        return list;
    }

    internal static (ID3D11Device Device, ID3D11DeviceContext Context, FeatureLevel FeatureLevel, GpuAdapterDescriptor Descriptor) CreateDeviceForAdapter(int adapterIndex)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        int hwOrdinal = 0;
        for (uint idx = 0; factory.EnumAdapters1(idx, out var adapter).Success; idx++)
        {
            using (adapter)
            {
                var desc = adapter.Description1;
                bool isSoftware = (desc.Flags & AdapterFlags.Software) != 0 || desc.VendorId == 0x1414;
                if (isSoftware) continue;

                if (hwOrdinal == adapterIndex)
                {
                    var hr = D3D11.D3D11CreateDevice(
                        adapter,
                        DriverType.Unknown,
                        DeviceCreationFlags.None,
                        [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
                        out var device,
                        out var fl,
                        out var context);

                    if (!hr.Success || device is null || context is null)
                        throw new InvalidOperationException($"Failed to initialize Direct3D 11 on '{desc.Description.Trim()}' (HRESULT 0x{hr.Code:X8}).");

                    string vendor = desc.VendorId switch
                    {
                        0x10DE => "NVIDIA",
                        0x1002 or 0x1022 => "AMD",
                        0x8086 => "Intel",
                        _ => $"0x{desc.VendorId:X4}"
                    };

                    ulong dedicatedBytes = ((UIntPtr)desc.DedicatedVideoMemory).ToUInt64();
                    ulong sharedBytes = ((UIntPtr)desc.SharedSystemMemory).ToUInt64();
                    var descriptor = new GpuAdapterDescriptor
                    {
                        AdapterIndex = hwOrdinal,
                        Name = desc.Description.Trim(),
                        VendorId = desc.VendorId,
                        DeviceId = desc.DeviceId,
                        VendorName = vendor,
                        DedicatedVideoMemoryBytes = (long)dedicatedBytes,
                        SharedSystemMemoryBytes = (long)sharedBytes,
                        Direct3DFeatureLevel = fl.ToString(),
                        SupportsDirectCompute5 = fl >= FeatureLevel.Level_11_0
                    };
                    return (device, context, fl, descriptor);
                }
                hwOrdinal++;
            }
        }

        throw new InvalidOperationException($"No hardware GPU adapter found at index {adapterIndex}.");
    }

    internal static ReadOnlyMemory<byte> CompileHlsl(string source, string entryPoint, string profile)
    {
        var result = Compiler.Compile(source, entryPoint, "SystemPulsePro.hlsl", profile, out var codeBlob, out var errBlob);
        using (errBlob)
        {
            if (result.Failure || codeBlob is null)
            {
                string err = errBlob is not null ? errBlob.AsString() : $"HRESULT 0x{result.Code:X8}";
                throw new InvalidOperationException($"HLSL compilation failed ({entryPoint}/{profile}): {err}");
            }
            using (codeBlob)
            {
                return codeBlob.AsBytes().ToArray();
            }
        }
    }

    internal static void WaitForGpuIdle(ID3D11Device device, ID3D11DeviceContext ctx)
    {
        using var query = device.CreateQuery(new QueryDescription(QueryType.Event));
        ctx.End(query);
        ctx.Flush();
        int spins = 0;
        while (!ctx.GetData<int>(query, out _))
        {
            if (device.DeviceRemovedReason.Failure)
                throw new GpuDeviceLostException($"GPU device removed/reset: 0x{device.DeviceRemovedReason.Code:X8}");
            // Never call Thread.Sleep(1) which quantizes timing to Windows' 15.625 ms timer tick (AUD-015)
            if (++spins > 256) Thread.Yield();
            else Thread.SpinWait(64);
        }
    }

    public static DiagnosticRunRecord RunBenchmark(GpuBenchmarkRequest request, CancellationToken ct)
    {
        var swTotal = Stopwatch.StartNew();
        int stageDurationSec = Math.Clamp(request.DurationSecondsPerStage <= 0 ? 4 : request.DurationSecondsPerStage, 2, 20);
        int width = Math.Clamp(request.RenderResolutionWidth <= 0 ? 1920 : request.RenderResolutionWidth, 640, 3840);
        int height = Math.Clamp(request.RenderResolutionHeight <= 0 ? 1080 : request.RenderResolutionHeight, 360, 2160);

        var (device, ctx, featureLevel, gpu) = CreateDeviceForAdapter(request.AdapterIndex);
        using (device)
        using (ctx)
        {
            var metrics = new List<DiagnosticMetricItem>();
            double avgFps = 0, onePctLowFps = 0, avgFrameMs = 0, p50FrameMs = 0, p95FrameMs = 0, p99FrameMs = 0;
            double computeGflops = 0, vramBwGbSec = 0;

            metrics.Add(new DiagnosticMetricItem("Dedicated Video Memory", $"{gpu.DedicatedVideoMemoryMb:N0}", "MiB", "Adapter Memory"));
            metrics.Add(new DiagnosticMetricItem("Shared System Memory", $"{gpu.SharedSystemMemoryMb:N0}", "MiB", "Adapter Memory"));

            void Report(double pct, string stage, string msg, double? p1 = null, string? u1 = null, double? p2 = null, string? u2 = null) =>
                WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                    DiagnosticToolKind.GpuBenchmark, pct, stage, msg, 0, 0, p1, u1, p2, u2));

            try
            {
                if (request.RunDirect3DRender)
                {
                    ct.ThrowIfCancellationRequested();
                    Report(10, "Direct3D 11 Graphics Shader & Texture Render", $"Rendering procedural 3D shader & texture pipeline at {width}×{height} on {gpu.Name}...");
                    var frameStats = RunDirect3DRenderStage(device, ctx, width, height, stageDurationSec, ct);
                    avgFps = frameStats.AverageFps;
                    onePctLowFps = frameStats.OnePercentLowFps;
                    avgFrameMs = frameStats.AverageFrameMs;
                    p50FrameMs = frameStats.P50FrameMs;
                    p95FrameMs = frameStats.P95FrameMs;
                    p99FrameMs = frameStats.P99FrameMs;
                    metrics.Add(new DiagnosticMetricItem($"Direct3D 11 Render Average FPS ({width}×{height})", $"{avgFps:F1}", "FPS", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("1% Low FPS", $"{onePctLowFps:F1}", "FPS", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("0.1% Low FPS", $"{frameStats.PointOnePercentLowFps:F1}", "FPS", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("Average GPU Frame Time", $"{avgFrameMs:F2}", "ms", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("Average CPU Submission Time", $"{frameStats.AverageCpuSubmissionMs:F3}", "ms", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("Median (P50) Frame Time", $"{p50FrameMs:F2}", "ms", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("P95 Frame Time", $"{p95FrameMs:F2}", "ms", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("P99 Frame Time", $"{p99FrameMs:F2}", "ms", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("P99.9 Frame Time", $"{frameStats.P999FrameMs:F2}", "ms", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("Shader Pixel Fill Rate", $"{(avgFps * width * height / 1_000_000.0):F1}", "MPixels/s", "Graphics Rendering"));
                    metrics.Add(new DiagnosticMetricItem("Frames Rendered", $"{frameStats.SampleCount}", "frames", "Graphics Rendering"));
                }

                if (request.RunDirectCompute)
                {
                    ct.ThrowIfCancellationRequested();
                    Report(48, "DirectCompute 5.0 FP32 Compute", $"Measuring hardware DirectCompute FP32 FMA throughput on {gpu.Name}...", avgFps > 0 ? avgFps : null, "FPS");
                    computeGflops = RunDirectComputeFp32Stage(device, ctx, stageDurationSec, ct);
                    metrics.Add(new DiagnosticMetricItem("DirectCompute FP32 Throughput", $"{computeGflops:F1}", "GFLOP/s", "GPU Compute"));
                }

                if (request.RunVramBandwidth)
                {
                    ct.ThrowIfCancellationRequested();
                    Report(78, "GPU VRAM Bandwidth", $"Measuring device-local VRAM copy bandwidth on {gpu.Name}...", computeGflops > 0 ? computeGflops : null, "GFLOP/s");
                    vramBwGbSec = RunVramBandwidthStage(device, ctx, gpu.DedicatedVideoMemoryBytes, stageDurationSec, ct);
                    metrics.Add(new DiagnosticMetricItem("GPU Device-Local VRAM Bandwidth", $"{vramBwGbSec:F1}", "GB/s", "VRAM Memory"));
                }
            }
            catch (GpuDeviceLostException ex)
            {
                WorkerIpc.EmitError(ex.Message, deviceLost: true);
                throw;
            }

            swTotal.Stop();
            double primaryVal = computeGflops > 0 ? computeGflops : (avgFps > 0 ? avgFps : vramBwGbSec);
            string primaryLabel = computeGflops > 0 ? "DirectCompute FP32 Throughput" : (avgFps > 0 ? $"D3D11 Graphics ({width}×{height})" : "VRAM Bandwidth");
            string primaryUnit = computeGflops > 0 ? "GFLOP/s" : (avgFps > 0 ? "FPS" : "GB/s");

            WorkerIpc.EmitProgress(new DiagnosticProgressUpdate(
                DiagnosticToolKind.GpuBenchmark, 100, "Completed", "GPU benchmark completed cleanly.", 0, 0, primaryVal, primaryUnit, avgFps > 0 ? avgFps : null, "FPS"));

            return new DiagnosticRunRecord
            {
                ToolKind = DiagnosticToolKind.GpuBenchmark,
                ToolDisplayName = "GPU Benchmark",
                EngineName = "SystemPulse Pro Direct3D 11 & DirectCompute Engine",
                EngineVersion = AppIdentity.Version,
                UpstreamAttribution = "Original MIT HLSL Graphics & DirectCompute 5.0 shaders executed via Windows Direct3D 11 / DXGI / D3DCompiler (Vortice.Windows MIT v3.8.3). Works across NVIDIA, AMD, and Intel GPUs.",
                ExecutedAtUtc = DateTime.UtcNow,
                DurationSeconds = Math.Round(swTotal.Elapsed.TotalSeconds, 2),
                FinalState = DiagnosticRunState.Completed,
                CompletionReason = "Completed cleanly on hardware GPU",
                HardwareSummary = $"{gpu.Name} ({gpu.VendorName}, {gpu.DedicatedVideoMemoryMb:N0} MiB Dedicated / {gpu.SharedSystemMemoryMb:N0} MiB Shared, {featureLevel})",
                ParametersSummary = $"Adapter={gpu.AdapterIndex}, Resolution={width}x{height}, StageDuration={stageDurationSec}s, D3D11={request.RunDirect3DRender}, Compute={request.RunDirectCompute}, VramBW={request.RunVramBandwidth}",
                PrimaryScoreLabel = primaryLabel,
                PrimaryScoreValue = Math.Round(primaryVal, 1),
                PrimaryScoreUnit = primaryUnit,
                Metrics = metrics,
                Notes = "Direct3D 11 render workload executes an original procedural raymarch + bilinear texture sampling shader offscreen. DirectCompute FP32 executes 256-thread workgroups of unrolled MAD instructions. VRAM bandwidth measures total device-local read+write copy throughput."
            };
        }
    }

    private static FrameTimingStatistics RunDirect3DRenderStage(
        ID3D11Device device, ID3D11DeviceContext ctx, int width, int height, int durationSec, CancellationToken ct)
    {
        var vsBytecode = CompileHlsl(RenderVertexShaderHlsl, "VSMain", "vs_5_0");
        var psBytecode = CompileHlsl(RenderPixelShaderHlsl, "PSMain", "ps_5_0");

        using var vs = device.CreateVertexShader(vsBytecode.Span);
        using var ps = device.CreatePixelShader(psBytecode.Span);
        using var rtTex = device.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, (uint)width, (uint)height, 1, 1, BindFlags.RenderTarget));
        using var rtv = device.CreateRenderTargetView(rtTex);

        // Generate 512x512 procedural RGBA test texture in VRAM (original asset)
        const int texDim = 512;
        var texData = new byte[texDim * texDim * 4];
        for (int y = 0; y < texDim; y++)
        {
            for (int x = 0; x < texDim; x++)
            {
                int o = (y * texDim + x) * 4;
                texData[o] = (byte)((x ^ y) & 0xFF);
                texData[o + 1] = (byte)(((x * 3 + y * 5) >> 1) & 0xFF);
                texData[o + 2] = (byte)(128 + (int)(127 * Math.Sin(x * 0.05) * Math.Cos(y * 0.05)));
                texData[o + 3] = 255;
            }
        }
        using var procTex = device.CreateTexture2D(
            texData,
            Format.R8G8B8A8_UNorm,
            texDim,
            texDim,
            1,
            1,
            BindFlags.ShaderResource);
        using var srv = device.CreateShaderResourceView(procTex);
        using var sampler = device.CreateSamplerState(SamplerDescription.LinearWrap);
        using var cb = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<FrameParams>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(vs);
        ctx.PSSetShader(ps);
        ctx.PSSetShaderResource(0, srv);
        ctx.PSSetSampler(0, sampler);
        ctx.PSSetConstantBuffer(0, cb);
        ctx.OMSetRenderTargets(rtv);
        ctx.RSSetViewport(new Viewport(0, 0, width, height));

        // Warmup 3 frames
        for (uint w = 0; w < 3; w++)
        {
            UpdateConstantBuffer(ctx, cb, new FrameParams { Time = w * 0.016f, Aspect = width / (float)height, FrameIndex = w, Intensity = 1.0f });
            ctx.Draw(3, 0);
        }
        WaitForGpuIdle(device, ctx);

        // Ring-buffered D3D11 GPU timestamp queries separate pure GPU execution time from CPU submission
        // without per-frame pipeline drains or Thread.Sleep(1) quantization (AUD-015)
        const int queryRingSize = 4;
        var disjointQueries = new ID3D11Query[queryRingSize];
        var startQueries = new ID3D11Query[queryRingSize];
        var endQueries = new ID3D11Query[queryRingSize];
        for (int i = 0; i < queryRingSize; i++)
        {
            disjointQueries[i] = device.CreateQuery(new QueryDescription(QueryType.TimestampDisjoint));
            startQueries[i] = device.CreateQuery(new QueryDescription(QueryType.Timestamp));
            endQueries[i] = device.CreateQuery(new QueryDescription(QueryType.Timestamp));
        }

        var gpuFrameTimesMs = new List<double>(512);
        var cpuSubmitTimesMs = new List<double>(512);
        var swWall = Stopwatch.StartNew();
        var swCpu = new Stopwatch();
        uint frame = 0;

        try
        {
            while (swWall.Elapsed.TotalSeconds < durationSec && !ct.IsCancellationRequested)
            {
                int slot = (int)(frame % queryRingSize);

                if (frame >= queryRingSize)
                {
                    if (TryReadGpuElapsedMs(device, ctx, disjointQueries[slot], startQueries[slot], endQueries[slot], out double gpuMs))
                        gpuFrameTimesMs.Add(gpuMs);
                }

                swCpu.Restart();
                ctx.Begin(disjointQueries[slot]);
                ctx.End(startQueries[slot]);
                UpdateConstantBuffer(ctx, cb, new FrameParams { Time = (float)swWall.Elapsed.TotalSeconds, Aspect = width / (float)height, FrameIndex = frame, Intensity = 1.0f });
                ctx.Draw(3, 0);
                ctx.End(endQueries[slot]);
                ctx.End(disjointQueries[slot]);
                swCpu.Stop();
                cpuSubmitTimesMs.Add(swCpu.Elapsed.TotalMilliseconds);
                frame++;
            }

            ctx.Flush();
            uint drainCount = Math.Min(frame, (uint)queryRingSize);
            for (uint d = 0; d < drainCount; d++)
            {
                int slot = (int)((frame - drainCount + d) % queryRingSize);
                if (TryReadGpuElapsedMs(device, ctx, disjointQueries[slot], startQueries[slot], endQueries[slot], out double gpuMs))
                    gpuFrameTimesMs.Add(gpuMs);
            }
        }
        finally
        {
            for (int i = 0; i < queryRingSize; i++)
            {
                disjointQueries[i].Dispose();
                startQueries[i].Dispose();
                endQueries[i].Dispose();
            }
        }

        return BenchmarkStatisticsMath.ComputeFrameTimingStatistics(gpuFrameTimesMs, cpuSubmitTimesMs);
    }

    private static bool TryReadGpuElapsedMs(
        ID3D11Device device,
        ID3D11DeviceContext ctx,
        ID3D11Query disjointQ,
        ID3D11Query startQ,
        ID3D11Query endQ,
        out double gpuMs)
    {
        gpuMs = 0;
        int spins = 0;
        QueryDataTimestampDisjoint disjoint;
        while (!ctx.GetData(disjointQ, out disjoint))
        {
            if (device.DeviceRemovedReason.Failure)
                throw new GpuDeviceLostException($"GPU device removed/reset: 0x{device.DeviceRemovedReason.Code:X8}");
            if (++spins > 256) Thread.Yield();
            else Thread.SpinWait(64);
        }

        if (disjoint.Disjoint || disjoint.Frequency == 0)
            return false;

        ulong tStart = 0, tEnd = 0;
        while (!ctx.GetData(startQ, out tStart)) Thread.SpinWait(32);
        while (!ctx.GetData(endQ, out tEnd)) Thread.SpinWait(32);

        if (tEnd <= tStart)
            return false;

        gpuMs = (tEnd - tStart) * 1000.0 / disjoint.Frequency;
        return gpuMs > 0 && !double.IsNaN(gpuMs) && !double.IsInfinity(gpuMs);
    }

    private static double RunDirectComputeFp32Stage(ID3D11Device device, ID3D11DeviceContext ctx, int durationSec, CancellationToken ct)
    {
        var csBytecode = CompileHlsl(ComputeFp32Hlsl, "CSMain", "cs_5_0");
        using var cs = device.CreateComputeShader(csBytecode.Span);

        const uint elemCount = 262_144; // 262K float4 elements = 4 MiB output
        const uint itersPerDispatch = 512;
        using var outBuf = device.CreateBuffer(new BufferDescription(elemCount * 16, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16));
        using var uav = device.CreateUnorderedAccessView(outBuf, new UnorderedAccessViewDescription(outBuf, Format.Unknown, 0, elemCount));
        using var cb = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<ComputeParams>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

        ctx.CSSetShader(cs);
        ctx.CSSetUnorderedAccessView(0, uav);
        ctx.CSSetConstantBuffer(0, cb);

        uint groups = (elemCount + 255) / 256;
        UpdateConstantBuffer(ctx, cb, new ComputeParams { Iterations = itersPerDispatch, ElementCount = elemCount, SeedA = 1.0001f, SeedB = 0.99999f });

        // Warmup
        ctx.Dispatch(groups, 1, 1);
        WaitForGpuIdle(device, ctx);

        double bestGflops = 0;
        // ComputeFp32Hlsl executes 76 FP32 FLOPs per iteration (AUD-015: previously undercounted at 64)
        double flopsPerDispatch = (double)elemCount * itersPerDispatch * 76.0;
        var swWall = Stopwatch.StartNew();
        int pass = 0;

        while (swWall.Elapsed.TotalSeconds < durationSec && !ct.IsCancellationRequested)
        {
            const int batchDispatches = 4;
            var sw = Stopwatch.StartNew();
            for (int b = 0; b < batchDispatches; b++)
                ctx.Dispatch(groups, 1, 1);
            WaitForGpuIdle(device, ctx);
            sw.Stop();

            double gflops = (flopsPerDispatch * batchDispatches) / (Math.Max(1e-6, sw.Elapsed.TotalSeconds) * 1e9);
            if (gflops > bestGflops) bestGflops = gflops;
            pass++;
        }

        ctx.CSSetUnorderedAccessView(0, null);
        return bestGflops;
    }

    private static double RunVramBandwidthStage(ID3D11Device device, ID3D11DeviceContext ctx, long dedicatedVramBytes, int durationSec, CancellationToken ct)
    {
        var csBytecode = CompileHlsl(VramBandwidthHlsl, "CSMain", "cs_5_0");
        using var cs = device.CreateComputeShader(csBytecode.Span);

        // Allocate safely bounded VRAM copy buffers (max 128 MiB each, never exceeding 1/6 of dedicated VRAM)
        long maxEach = dedicatedVramBytes > 0 ? Math.Min(128L * 1024 * 1024, dedicatedVramBytes / 6) : 32L * 1024 * 1024;
        uint bufBytes = (uint)Math.Clamp(maxEach & ~4095L, 16L * 1024 * 1024, 128L * 1024 * 1024);
        uint elemCount = bufBytes / 16; // uint4 elements

        using var srcBuf = device.CreateBuffer(new BufferDescription(bufBytes, BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16));
        using var dstBuf = device.CreateBuffer(new BufferDescription(bufBytes, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16));
        using var srv = device.CreateShaderResourceView(srcBuf, new ShaderResourceViewDescription(srcBuf, Format.Unknown, 0, elemCount));
        using var uav = device.CreateUnorderedAccessView(dstBuf, new UnorderedAccessViewDescription(dstBuf, Format.Unknown, 0, elemCount));
        using var cb = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<BwParams>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

        ctx.CSSetShader(cs);
        ctx.CSSetShaderResource(0, srv);
        ctx.CSSetUnorderedAccessView(0, uav);
        ctx.CSSetConstantBuffer(0, cb);

        // Max Dispatch X in D3D11 is 65535 -> 65535 * 256 = 16,776,960 elements (> 256 MiB)
        uint groups = Math.Min(65535u, (elemCount + 255) / 256);
        uint actualElemCount = Math.Min(elemCount, groups * 256);
        double bytesMovedPerDispatch = actualElemCount * 16.0 * 2.0; // Read + Write in VRAM

        UpdateConstantBuffer(ctx, cb, new BwParams { ElementCount = actualElemCount, PassSeed = 0x12345678 });
        ctx.Dispatch(groups, 1, 1);
        WaitForGpuIdle(device, ctx);

        double bestGbSec = 0;
        var swWall = Stopwatch.StartNew();
        uint pass = 0;

        while (swWall.Elapsed.TotalSeconds < durationSec && !ct.IsCancellationRequested)
        {
            UpdateConstantBuffer(ctx, cb, new BwParams { ElementCount = actualElemCount, PassSeed = 0x1000u + pass++ });
            const int batch = 6;
            var sw = Stopwatch.StartNew();
            for (int b = 0; b < batch; b++)
                ctx.Dispatch(groups, 1, 1);
            WaitForGpuIdle(device, ctx);
            sw.Stop();

            double gbSec = (bytesMovedPerDispatch * batch) / (Math.Max(1e-6, sw.Elapsed.TotalSeconds) * 1e9);
            if (gbSec > bestGbSec) bestGbSec = gbSec;
        }

        ctx.CSSetShaderResource(0, null);
        ctx.CSSetUnorderedAccessView(0, null);
        return bestGbSec;
    }

    internal static void UpdateConstantBuffer<T>(ID3D11DeviceContext ctx, ID3D11Buffer buffer, T data) where T : unmanaged
    {
        var mapped = ctx.Map(buffer, 0, MapMode.WriteDiscard);
        try
        {
            unsafe
            {
                *(T*)mapped.DataPointer = data;
            }
        }
        finally
        {
            ctx.Unmap(buffer, 0);
        }
    }
}

internal sealed class GpuDeviceLostException(string message) : Exception(message);
