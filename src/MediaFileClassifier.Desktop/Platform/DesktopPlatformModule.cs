using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Abstractions.NativeDependencies;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Watching;
using MediaFileClassifier.Infrastructure.Files;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Shell.Tray;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Registers the Windows implementations of the platform abstractions (E01-S07).
/// </summary>
internal static class DesktopPlatformModule
{
    /// <summary>
    /// Adds the Windows platform services. Call it before the shared layers' modules.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddDesktopPlatform(this IServiceCollection services)
    {
        services.TryAddSingleton<IPlatformServices, WindowsPlatformServices>();
        services.TryAddSingleton<IFileDialogs, WindowsFileDialogs>();
        services.TryAddSingleton<IExternalPlayers, WindowsExternalPlayers>();
        services.TryAddSingleton<IMediaFileSource, FileSystemMediaFileSource>();
        services.TryAddSingleton<WindowsEjectNotifications>();
        services.TryAddSingleton<IEjectNotifications>(provider => provider.GetRequiredService<WindowsEjectNotifications>());

        // Watchers let go of a folder whose drive is being ejected (E04-S04-T01).
        services.TryAddSingleton<IFolderWatcherFactory>(provider =>
            new EjectAwareFolderWatcherFactory(new FileSystemFolderWatcherFactory(), provider.GetRequiredService<IEjectNotifications>()));
        services.TryAddSingleton<IPlatformImageCodec, WindowsImageCodec>();
        services.TryAddSingleton<IHardwareDetector, WindowsHardwareDetector>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<INativeDependencyProbe, SkiaSharpProbe>());
        services.TryAddSingleton<IKeyboardLayout, WindowsKeyboardLayout>();
        services.TryAddSingleton<IVolumeLocator, WindowsVolumeLocator>();
        services.TryAddSingleton<IFolderLocationProbe, WindowsFolderLocationProbe>();
        services.TryAddSingleton<IFileTrash, WindowsFileTrash>();
        services.TryAddSingleton<WindowsVolumeWatcher>();
        services.TryAddSingleton<IVolumeWatcher>(provider => provider.GetRequiredService<WindowsVolumeWatcher>());
        services.TryAddSingleton<WindowsPowerStatus>();
        services.TryAddSingleton<IPowerStatus>(provider => provider.GetRequiredService<WindowsPowerStatus>());
        services.TryAddSingleton<WindowsUserActivityMonitor>();
        services.TryAddSingleton<IUserActivityMonitor>(provider => provider.GetRequiredService<WindowsUserActivityMonitor>());
        services.TryAddSingleton<IFullScreenMonitor, WindowsFullScreenMonitor>();
        services.TryAddSingleton<WindowsAnimationSettings>();
        services.TryAddSingleton<IAnimationSettings>(provider => provider.GetRequiredService<WindowsAnimationSettings>());
        services.TryAddSingleton<IShutdownBlocker, WindowsShutdownBlocker>();
        services.TryAddSingleton<ITrayIcon, WindowsTrayIcon>();
        services.TryAddSingleton<CopyRequestServer>();
        services.TryAddSingleton<WindowsNotifications>();
        services.TryAddSingleton<ISystemNotifications>(provider => provider.GetRequiredService<WindowsNotifications>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICopyRequestHandler, OpenNotificationHereRequest>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICopyRequestHandler, OpenNotificationRequest>());
        return services;
    }
}
