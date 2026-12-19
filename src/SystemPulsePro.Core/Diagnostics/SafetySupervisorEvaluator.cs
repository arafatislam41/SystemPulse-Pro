namespace SystemPulsePro.Core.Diagnostics;

/// <summary>
/// Pure, deterministic safety policy evaluator shared across all benchmarks and stress tests.
/// Enforces explicit user initiation boundaries, mutual exclusion, thermal cutoffs, OS memory/VRAM
/// headroom reservations (preventing OS paging onto unhealthy disks), and sensor-availability guards.
/// </summary>
public static class SafetySupervisorEvaluator
{
    public static bool IsIntensiveTool(DiagnosticToolKind tool) => tool is
        DiagnosticToolKind.CpuBenchmark or
        DiagnosticToolKind.MemoryBenchmark or
        DiagnosticToolKind.GpuBenchmark or
        DiagnosticToolKind.CpuStressTest or
        DiagnosticToolKind.GpuStressTest or
        DiagnosticToolKind.RamTester or
        DiagnosticToolKind.VramTester or
        DiagnosticToolKind.DiskBenchmark;

    public static bool IsStressTool(DiagnosticToolKind tool) => tool is
        DiagnosticToolKind.CpuStressTest or
        DiagnosticToolKind.GpuStressTest or
        DiagnosticToolKind.RamTester or
        DiagnosticToolKind.VramTester;

    public static long ComputeSafeRamAllocationLimitMb(long totalRamMb, long availableRamMb, SafetyPolicyConfig policy)
    {
        if (totalRamMb <= 0 || availableRamMb <= 0)
            return 0;

        long reserveByFraction = (long)Math.Ceiling(totalRamMb * Math.Clamp(policy.MinReservedSystemRamFraction, 0.15, 0.60));
        long requiredReserveMb = Math.Max(policy.MinReservedSystemRamMb, reserveByFraction);
        long safeBudget = availableRamMb - requiredReserveMb;
        return Math.Max(0, safeBudget);
    }

    public static long ComputeSafeVramAllocationLimitMb(long dedicatedVramMb, SafetyPolicyConfig policy)
    {
        if (dedicatedVramMb <= 0)
            return 0;

        long capByFraction = (long)Math.Floor(dedicatedVramMb * Math.Clamp(policy.MaxVramAllocationFraction, 0.25, 0.80));
        long capByReserve = dedicatedVramMb - Math.Max(256, policy.MinReservedVramMb);
        return Math.Max(0, Math.Min(capByFraction, capByReserve));
    }

    public static SafetyPreCheckResult EvaluatePreCheck(SafetyPreCheckContext context, SafetyPolicyConfig policy)
    {
        var warnings = new List<string>();

        if (context.IsAnotherIntensiveTestRunning)
        {
            return new SafetyPreCheckResult
            {
                IsAllowed = false,
                HardBlockReason = $"Another intensive workload ({context.ActiveOtherTool}) is already running. Stop it before starting {context.Tool}.",
                CpuThermalSensorAvailable = context.CurrentCpuTempC.HasValue,
                GpuThermalSensorAvailable = context.CurrentGpuTempC.HasValue
            };
        }

        int effectiveMaxDuration = Math.Clamp(context.RequestedDurationSeconds <= 0 ? 30 : context.RequestedDurationSeconds, 5, Math.Max(15, policy.MaxDurationSeconds));
        int effectiveMaxIntensity = Math.Clamp(context.RequestedIntensityPercent <= 0 ? 85 : context.RequestedIntensityPercent, 10, 100);
        long safeRamLimit = ComputeSafeRamAllocationLimitMb(context.TotalSystemRamMb, context.AvailableSystemRamMb, policy);
        long safeVramLimit = ComputeSafeVramAllocationLimitMb(context.DedicatedGpuVramMb, policy);

        if (context.IsTelemetryStaleOrPaused && IsStressTool(context.Tool))
        {
            return new SafetyPreCheckResult
            {
                IsAllowed = false,
                HardBlockReason = $"Hardware thermal telemetry is paused or stale. Resume live monitoring before starting {context.Tool} so thermal safety cutoffs remain active.",
                CpuThermalSensorAvailable = false,
                GpuThermalSensorAvailable = false,
                EffectiveMaxDurationSeconds = effectiveMaxDuration,
                EffectiveMaxIntensityPercent = effectiveMaxIntensity,
                SafeRamAllocationLimitMb = safeRamLimit,
                SafeVramAllocationLimitMb = safeVramLimit
            };
        }

        // Pre-test thermal check: never start an intensive workload if hardware is ALREADY near/above thermal ceiling
        if (context.Tool is DiagnosticToolKind.CpuStressTest or DiagnosticToolKind.CpuBenchmark)
        {
            if (context.CurrentCpuTempC.HasValue && context.CurrentCpuTempC.Value >= policy.MaxCpuTempC - 3.0)
            {
                return new SafetyPreCheckResult
                {
                    IsAllowed = false,
                    HardBlockReason = $"CPU temperature is already {context.CurrentCpuTempC.Value:F1} °C (limit {policy.MaxCpuTempC:F0} °C). Allow cooling before running intensive CPU workloads.",
                    CpuThermalSensorAvailable = true,
                    GpuThermalSensorAvailable = context.CurrentGpuTempC.HasValue,
                    EffectiveMaxDurationSeconds = effectiveMaxDuration,
                    EffectiveMaxIntensityPercent = effectiveMaxIntensity,
                    SafeRamAllocationLimitMb = safeRamLimit,
                    SafeVramAllocationLimitMb = safeVramLimit
                };
            }
        }

        if (context.Tool is DiagnosticToolKind.GpuStressTest or DiagnosticToolKind.GpuBenchmark or DiagnosticToolKind.VramTester)
        {
            if (!context.HasSupportedGpuAdapter)
            {
                return new SafetyPreCheckResult
                {
                    IsAllowed = false,
                    HardBlockReason = "No supported Direct3D 11 hardware graphics adapter was detected for GPU workloads.",
                    CpuThermalSensorAvailable = context.CurrentCpuTempC.HasValue,
                    GpuThermalSensorAvailable = context.CurrentGpuTempC.HasValue
                };
            }

            if (context.CurrentGpuTempC.HasValue && context.CurrentGpuTempC.Value >= policy.MaxGpuTempC - 3.0)
            {
                return new SafetyPreCheckResult
                {
                    IsAllowed = false,
                    HardBlockReason = $"GPU temperature is already {context.CurrentGpuTempC.Value:F1} °C (limit {policy.MaxGpuTempC:F0} °C). Allow cooling before starting GPU testing.",
                    CpuThermalSensorAvailable = context.CurrentCpuTempC.HasValue,
                    GpuThermalSensorAvailable = true
                };
            }
        }

        // Sensor-unavailable guard for CPU Stress Test (e.g., Standard Mode without Admin + PawnIO)
        if (context.Tool == DiagnosticToolKind.CpuStressTest && !context.CurrentCpuTempC.HasValue)
        {
            if (!policy.AllowConservativeFallbackWithoutCpuTemp)
            {
                return new SafetyPreCheckResult
                {
                    IsAllowed = false,
                    RequiresConservativeConsent = true,
                    HardBlockReason = "CPU thermal telemetry is unavailable in Standard Mode. Enable Advanced Mode (Administrator + PawnIO) for live thermal protection, or explicitly opt into the conservative bounded fallback (max 30 s, <= 50% intensity).",
                    Warnings =
                    [
                        "CPU package temperature sensor is not currently readable.",
                        "Uncontrolled high-intensity CPU stress testing is blocked when thermal protection cannot be verified."
                    ],
                    EffectiveMaxDurationSeconds = Math.Min(effectiveMaxDuration, policy.ConservativeFallbackMaxSeconds),
                    EffectiveMaxIntensityPercent = Math.Min(effectiveMaxIntensity, policy.ConservativeFallbackMaxIntensityPercent),
                    SafeRamAllocationLimitMb = safeRamLimit,
                    SafeVramAllocationLimitMb = safeVramLimit,
                    CpuThermalSensorAvailable = false,
                    GpuThermalSensorAvailable = context.CurrentGpuTempC.HasValue
                };
            }

            effectiveMaxDuration = Math.Min(effectiveMaxDuration, policy.ConservativeFallbackMaxSeconds);
            effectiveMaxIntensity = Math.Min(effectiveMaxIntensity, policy.ConservativeFallbackMaxIntensityPercent);
            warnings.Add($"CPU temperature sensor unavailable: conservative safety cap enforced ({effectiveMaxDuration} s max, {effectiveMaxIntensity}% max intensity).");
        }

        // Sensor-unavailable guard for GPU Stress Test and VRAM Tester (AUD-002)
        if ((context.Tool == DiagnosticToolKind.GpuStressTest || context.Tool == DiagnosticToolKind.VramTester) &&
            !context.CurrentGpuTempC.HasValue)
        {
            effectiveMaxDuration = Math.Min(effectiveMaxDuration, policy.ConservativeFallbackMaxSeconds);
            effectiveMaxIntensity = Math.Min(effectiveMaxIntensity, policy.ConservativeFallbackMaxIntensityPercent);
            warnings.Add($"GPU temperature sensor unavailable for selected adapter: conservative cap applied ({effectiveMaxDuration} s max, {effectiveMaxIntensity}% max intensity).");
        }

        // RAM allocation headroom enforcement (prevents OS paging to deteriorating disks)
        if (context.Tool is DiagnosticToolKind.RamTester or DiagnosticToolKind.MemoryBenchmark)
        {
            if (safeRamLimit < 64)
            {
                return new SafetyPreCheckResult
                {
                    IsAllowed = false,
                    HardBlockReason = $"Insufficient free system RAM ({context.AvailableSystemRamMb:N0} MiB available) to reserve safe OS headroom without risking disk paging.",
                    SafeRamAllocationLimitMb = safeRamLimit,
                    CpuThermalSensorAvailable = context.CurrentCpuTempC.HasValue,
                    GpuThermalSensorAvailable = context.CurrentGpuTempC.HasValue
                };
            }

            if (context.RequestedRamAllocationMb > safeRamLimit)
            {
                warnings.Add($"Requested RAM allocation ({context.RequestedRamAllocationMb:N0} MiB) exceeds safe OS-reserved cap and will be clamped to {safeRamLimit:N0} MiB to prevent disk paging.");
            }
        }

        // VRAM allocation headroom enforcement (prevents DWM/desktop compositor starvation)
        if (context.Tool == DiagnosticToolKind.VramTester)
        {
            if (safeVramLimit < 64)
            {
                return new SafetyPreCheckResult
                {
                    IsAllowed = false,
                    HardBlockReason = $"Insufficient dedicated GPU VRAM ({context.DedicatedGpuVramMb:N0} MiB) to reserve safe Windows display headroom.",
                    SafeVramAllocationLimitMb = safeVramLimit,
                    CpuThermalSensorAvailable = context.CurrentCpuTempC.HasValue,
                    GpuThermalSensorAvailable = context.CurrentGpuTempC.HasValue
                };
            }

            if (context.RequestedVramAllocationMb > safeVramLimit)
            {
                warnings.Add($"Requested VRAM allocation ({context.RequestedVramAllocationMb:N0} MiB) exceeds safe desktop-reserved cap and will be clamped to {safeVramLimit:N0} MiB.");
            }
        }

        return new SafetyPreCheckResult
        {
            IsAllowed = true,
            Warnings = warnings,
            EffectiveMaxDurationSeconds = effectiveMaxDuration,
            EffectiveMaxIntensityPercent = effectiveMaxIntensity,
            SafeRamAllocationLimitMb = safeRamLimit,
            SafeVramAllocationLimitMb = safeVramLimit,
            CpuThermalSensorAvailable = context.CurrentCpuTempC.HasValue,
            GpuThermalSensorAvailable = context.CurrentGpuTempC.HasValue
        };
    }

    public static SafetyEvaluationDecision EvaluateLiveSafety(SafetyLiveTelemetry live, SafetyPolicyConfig policy)
    {
        if (live.GpuDeviceLost && policy.AbortOnGpuDeviceLost)
        {
            return new SafetyEvaluationDecision
            {
                ShouldAbort = true,
                IsDeviceLost = true,
                AbortReason = "Emergency Stop: Graphics device reset or TDR timeout (DXGI_ERROR_DEVICE_REMOVED / DEVICE_RESET) detected."
            };
        }

        if (live.WheaErrorsDelta > 0 && policy.AbortOnWheaError)
        {
            return new SafetyEvaluationDecision
            {
                ShouldAbort = true,
                IsWheaErrorDetected = true,
                AbortReason = $"Emergency Stop: {live.WheaErrorsDelta} new Windows WHEA hardware error event(s) detected during testing."
            };
        }

        if (live.IsTelemetryStaleOrPaused && live.TelemetryStaleSeconds >= 8.0 && IsStressTool(live.Tool))
        {
            return new SafetyEvaluationDecision
            {
                ShouldAbort = true,
                IsWatchdogExpired = true,
                AbortReason = $"Emergency Stop: Hardware thermal telemetry became paused or stale for {live.TelemetryStaleSeconds:F1} s during {live.Tool}. Stopping to prevent unmonitored thermal load."
            };
        }

        if (live.CpuTempC.HasValue && live.CpuTempC.Value >= policy.MaxCpuTempC)
        {
            return new SafetyEvaluationDecision
            {
                ShouldAbort = true,
                IsThermalLimitExceeded = true,
                AbortReason = $"Emergency Thermal Stop: CPU temperature reached {live.CpuTempC.Value:F1} °C (safety limit {policy.MaxCpuTempC:F0} °C)."
            };
        }

        if (live.GpuTempC.HasValue && live.GpuTempC.Value >= policy.MaxGpuTempC)
        {
            return new SafetyEvaluationDecision
            {
                ShouldAbort = true,
                IsThermalLimitExceeded = true,
                AbortReason = $"Emergency Thermal Stop: GPU temperature reached {live.GpuTempC.Value:F1} °C (safety limit {policy.MaxGpuTempC:F0} °C)."
            };
        }

        if (live.VramTempC.HasValue && live.VramTempC.Value >= policy.MaxVramTempC)
        {
            return new SafetyEvaluationDecision
            {
                ShouldAbort = true,
                IsThermalLimitExceeded = true,
                AbortReason = $"Emergency Thermal Stop: GPU VRAM temperature reached {live.VramTempC.Value:F1} °C (safety limit {policy.MaxVramTempC:F0} °C)."
            };
        }

        if (live.CalculationErrors > 0 && policy.AbortOnCalculationError && IsStressTool(live.Tool))
        {
            return new SafetyEvaluationDecision
            {
                ShouldAbort = true,
                IsCalculationErrorAbort = true,
                AbortReason = $"Stability Stop: {live.CalculationErrors} deterministic verification error(s) detected."
            };
        }

        if (live.SecondsSinceLastWorkerHeartbeat > Math.Max(5, policy.WatchdogTimeoutSeconds))
        {
            return new SafetyEvaluationDecision
            {
                ShouldAbort = true,
                IsWatchdogExpired = true,
                AbortReason = $"Watchdog Stop: Isolated workload worker stopped responding for {live.SecondsSinceLastWorkerHeartbeat:F0} s."
            };
        }

        int hardCeiling = Math.Max(15, live.EffectiveMaxDurationSeconds) + 15;
        if (live.ElapsedSeconds > hardCeiling)
        {
            return new SafetyEvaluationDecision
            {
                ShouldAbort = true,
                IsDurationExceeded = true,
                AbortReason = $"Watchdog Stop: Workload exceeded its bounded maximum duration ({live.EffectiveMaxDurationSeconds} s)."
            };
        }

        string? warning = null;
        if (live.CpuTempC.HasValue && live.CpuTempC.Value >= policy.MaxCpuTempC - 6.0)
            warning = $"Approaching CPU thermal ceiling ({live.CpuTempC.Value:F1} °C / {policy.MaxCpuTempC:F0} °C).";
        else if (live.GpuTempC.HasValue && live.GpuTempC.Value >= policy.MaxGpuTempC - 6.0)
            warning = $"Approaching GPU thermal ceiling ({live.GpuTempC.Value:F1} °C / {policy.MaxGpuTempC:F0} °C).";

        return new SafetyEvaluationDecision
        {
            ShouldAbort = false,
            WarningMessage = warning
        };
    }
}
