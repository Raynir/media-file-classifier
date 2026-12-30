using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Discovery;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.Abstractions.Hashing;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Matching;
using MediaFileClassifier.Infrastructure.Abstractions.NativeDependencies;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Capabilities;
using MediaFileClassifier.Infrastructure.Diagnostics;
using MediaFileClassifier.Infrastructure.Discovery;
using MediaFileClassifier.Infrastructure.Hardware;
using MediaFileClassifier.Infrastructure.Hashing;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Infrastructure.Matching;
using MediaFileClassifier.Infrastructure.NativeDependencies;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaFileClassifier.Infrastructure;

/// <summary>
/// Registers the general infrastructure implementations.
/// </summary>
public static class InfrastructureModule
{
    /// <summary>
    /// Adds the general infrastructure services. Services a platform head registered first are kept.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.TryAddSingleton<IAppPaths, AppPaths>();
        services.TryAddSingleton<ISettingsService, JsonSettingsService>();

        // Crash reports and diagnostics (E19-S08). The desktop head registers its run marker first, as it begins at startup.
        services.TryAddSingleton<IRunMarker, FileRunMarker>();
        services.TryAddSingleton<ILogReader, LogFileReader>();
        services.TryAddSingleton<ICrashReportStore, CrashReportStore>();
        services.TryAddSingleton<Abstractions.Notifications.INotificationHistoryStore, Notifications.FileNotificationHistoryStore>();
        services.TryAddSingleton<ILibrarySettingValues, NoLibrarySettingValues>();
        services.TryAddSingleton<ISettingsStore, SettingsStore>();
        services.TryAddSingleton<IHardwareOverrides>(provider => new SettingsHardwareOverrides(provider));
        services.TryAddSingleton<ILibrarySession, LibrarySession>();
        services.TryAddSingleton<Abstractions.Platform.IVolumeWatcher, Files.NoVolumeWatcher>();
        services.TryAddSingleton<Abstractions.Platform.IVolumeLocator, Files.NoVolumeLocator>();
        services.TryAddSingleton<Abstractions.Platform.IFolderLocationProbe, Files.PathFolderLocationProbe>();
        services.TryAddSingleton<Abstractions.Platform.IPowerStatus, Platform.NoPowerStatus>();
        services.TryAddSingleton<Abstractions.Platform.IUserActivityMonitor, Platform.NoUserActivityMonitor>();
        services.TryAddSingleton<Abstractions.Platform.IFullScreenMonitor, Platform.NoFullScreenMonitor>();
        services.TryAddSingleton<ILibraryLocations, LibraryLocations>();
        services.TryAddSingleton<ILibraryDiskUsage, LibraryDiskUsageMeter>();
        services.TryAddSingleton<IAppDataUsage, AppDataUsageMeter>();
        services.TryAddSingleton<IHardwareDetector, PortableHardwareDetector>();
        services.TryAddSingleton<IHardwareInfo, HardwareInfo>();
        services.TryAddSingleton(provider => new ProcessingSettings(provider.GetRequiredService<IHardwareInfo>().DefaultParallelism));
        for (var index = 0; index < ProcessingSettings.SettingCount; index++)
        {
            // The five processing settings (E17-S03); the CPU default depends on the hardware, so they're made from it.
            var position = index;
            services.AddSingleton<SettingDefinition>(provider => provider.GetRequiredService<ProcessingSettings>().All[position]);
        }
        services.TryAddSingleton<ICapabilityService, CapabilityService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICapabilityContributor, PlatformCapabilityContributor>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICapabilityContributor, NativeDependencyCapabilityContributor>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<INativeDependencyProbe, FfmpegProbe>(
            provider => new FfmpegProbe(FfmpegProbe.GetDefaultSearchDirectories(provider.GetService<IAppPaths>()?.FfmpegDirectory))));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IFolderDiscovery, FolderDiscovery>();
        services.TryAddSingleton<IFileHasher, XxHashFileHasher>();
        services.TryAddSingleton<IPerceptualHasher, SkiaPerceptualHasher>();
        services.TryAddSingleton<IMediaHasher, MediaHasher>();
        services.TryAddSingleton<IFileMatcherFactory, FileMatcherFactory>();
        return services;
    }
}
