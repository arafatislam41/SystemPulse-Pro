using Microsoft.Extensions.DependencyInjection;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.Drivers;
using SystemPulsePro.Infrastructure.Hardware;
using SystemPulsePro.Infrastructure.Persistence;
using SystemPulsePro.Infrastructure.Suite;
using SystemPulsePro.Infrastructure.System;
using SystemPulsePro.Infrastructure.Updates;

namespace SystemPulsePro.Infrastructure;

public static class InfrastructureServiceRegistration
{
    public static IServiceCollection AddSystemPulseInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<ComputerAgeAndUsageService>();
        services.AddSingleton<DiskPartitionService>();
        services.AddSingleton<CrystalDiskStorageProbeService>();
        services.AddSingleton<WmiHardwareInventoryService>();
        services.AddSingleton<IHardwareInventoryService>(sp => sp.GetRequiredService<WmiHardwareInventoryService>());
        services.AddSingleton<ISmartDiagnosticsService, SmartCtlDiagnosticsService>();
        services.AddSingleton<IHardwareMonitorService, LibreHardwareMonitorService>();
        services.AddSingleton<IBenchmarkService>(sp => new DiskSpdBenchmarkService(
            sp.GetRequiredService<ISmartDiagnosticsService>(),
            sp.GetRequiredService<ISafetySupervisor>()));
        services.AddSingleton<IHistoryRepository>(_ => new SqliteHistoryRepository());
        services.AddSingleton<ISettingsService>(_ => new JsonSettingsService());
        services.AddSingleton<ISystemPrivilegeService, SystemPrivilegeService>();
        services.AddSingleton<IReportExportService, ReportExportService>();
        services.AddSingleton<AlertEvaluator>();

        // v1.2.0 Advanced Performance & Stability Suite services
        services.AddSingleton<IHardwareTopologyService, WindowsHardwareTopologyService>();
        services.AddSingleton<IThermalThrottlingDetector, ThermalThrottlingDetectorService>();
        services.AddSingleton<IBottleneckAnalyzer, BottleneckAnalyzerService>();
        services.AddSingleton<IWheaMonitorService, WheaEventMonitorService>();
        services.AddSingleton<SafetySupervisorService>();
        services.AddSingleton<ISafetySupervisor>(sp => sp.GetRequiredService<SafetySupervisorService>());
        services.AddSingleton<IGpuAdapterDiscoveryService>(sp => sp.GetRequiredService<SafetySupervisorService>());

        // v1.2.2 Secure Auto-Update & Authenticode trust services
        services.AddSingleton<IAuthenticodeVerifier, WindowsAuthenticodeVerifier>();
        services.AddSingleton<IApplicationUpdateService>(sp => new GitHubReleaseUpdateService(
            sp.GetRequiredService<IAuthenticodeVerifier>(),
            sp.GetRequiredService<ISafetySupervisor>(),
            sp.GetRequiredService<ISettingsService>()));

        // v1.4.0 Integrated Driver Manager services (Clean-room MIT + SDI-compatible index provider)
        services.AddSingleton<IDriverInventoryService, WindowsDriverInventoryService>();
        services.AddSingleton<SdiDriverIndexProvider>();
        services.AddSingleton<IDriverIndexProvider>(sp => sp.GetRequiredService<SdiDriverIndexProvider>());
        services.AddSingleton<DriverMatchingService>();
        services.AddSingleton<IDriverDownloadService>(_ => new DriverDownloadService());
        services.AddSingleton<IDriverSignatureVerifier, DriverSignatureVerifier>();
        services.AddSingleton<IDriverBackupService, DriverBackupService>();
        services.AddSingleton<IDriverHistoryService>(_ => new SqliteDriverHistoryService());
        services.AddSingleton<DriverInstallationService>(sp => new DriverInstallationService(
            sp.GetRequiredService<IDriverInventoryService>(),
            sp.GetRequiredService<IDriverSignatureVerifier>(),
            sp.GetRequiredService<IDriverBackupService>(),
            sp.GetRequiredService<IDriverHistoryService>(),
            sp.GetRequiredService<ISafetySupervisor>()));
        services.AddSingleton<IDriverInstallationService>(sp => sp.GetRequiredService<DriverInstallationService>());
        services.AddSingleton<IDriverRollbackService>(sp => sp.GetRequiredService<DriverInstallationService>());
        return services;
    }
}
