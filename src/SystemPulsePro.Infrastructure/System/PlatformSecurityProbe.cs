using System.Management;
using Microsoft.Win32;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Infrastructure.System;

/// <summary>
/// Safe read-only probe for Windows Activation, TPM, and UEFI Secure Boot status.
/// Never modifies system configuration and never requires administrator elevation.
/// </summary>
public static class PlatformSecurityProbe
{
    public static SystemPlatformSecurityInfo Probe()
    {
        return new SystemPlatformSecurityInfo
        {
            SecureBootStatus = ReadSecureBootStatus(),
            TpmStatus = ReadTpmStatus(),
            WindowsActivationStatus = ReadWindowsActivationStatus()
        };
    }

    private static string ReadSecureBootStatus()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (key?.GetValue("UEFISecureBootEnabled") is int val)
                return val == 1 ? "Enabled" : "Disabled";
            return "Not Supported / Legacy BIOS";
        }
        catch
        {
            return "Unavailable";
        }
    }

    private static string ReadTpmStatus()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftTpm", "SELECT SpecVersion, IsActivated_InitialValue, IsEnabled_InitialValue FROM Win32_Tpm");
            foreach (var obj in searcher.Get())
            {
                string spec = obj["SpecVersion"]?.ToString() ?? "Unknown";
                bool enabled = obj["IsEnabled_InitialValue"] is bool e && e;
                bool activated = obj["IsActivated_InitialValue"] is bool a && a;
                return enabled && activated ? $"Present & Active (Spec {spec})" : $"Present (Spec {spec})";
            }
        }
        catch
        {
            // Standard users may not have WMI access to MicrosoftTpm; fall back to read-only registry check
        }

        try
        {
            using var tpmKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\TPM");
            if (tpmKey is not null)
                return "TPM Driver Registered (details require Admin)";
        }
        catch { }

        return "Unavailable";
    }

    private static string ReadWindowsActivationStatus()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationId='55c92734-d682-4d71-98e3-d6ec3f16059f' AND PartialProductKey IS NOT NULL");
            foreach (var obj in searcher.Get())
            {
                int status = Convert.ToInt32(obj["LicenseStatus"] ?? 0);
                return status switch
                {
                    1 => "Licensed (Activated)",
                    2 => "Out-of-Box Grace",
                    3 => "Out-of-Tolerance Grace",
                    4 => "Non-Genuine Grace",
                    5 => "Notification Mode",
                    6 => "Extended Grace",
                    _ => "Unlicensed"
                };
            }
            return "Not Detected";
        }
        catch
        {
            return "Unavailable";
        }
    }
}
