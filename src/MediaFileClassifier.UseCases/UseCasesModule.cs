using MediaFileClassifier.Infrastructure.Abstractions.Errors;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Import.Stages;
using MediaFileClassifier.UseCases.Libraries.RemoveFolder;
using MediaFileClassifier.UseCases.Rescan;
using MediaFileClassifier.UseCases.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaFileClassifier.UseCases;

/// <summary>
/// Registers the use case layer.
/// </summary>
public static class UseCasesModule
{
    /// <summary>
    /// Adds MediatR with every handler in this assembly (D063), the settings registry (E17-S01), the media browser's result
    /// source (E14-S01), the import pipeline's stages (E03-S07) and the folder removal stage (E02-S03).
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddUseCases(this IServiceCollection services)
    {
        services.AddMediatR(config => config.RegisterServicesFromAssembly(typeof(UseCasesModule).Assembly));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SettingRegistry>();
        services.TryAddSingleton<Search.Filters.FilterRegistry>();
        services.TryAddSingleton<Search.Query.QueryMapper>();
        services.TryAddSingleton<Infrastructure.Abstractions.AI.IAnalysisProvenanceSource, Analysis.Outdated.AnalysisProvenanceSource>();
        services.TryAddSingleton<Search.Filters.CustomFieldFilters>();
        services.TryAddSingleton<Search.Filters.FilterStateSerializer>();
        services.TryAddSingleton<Search.Filters.FilterStatePersistence>();
        services.TryAddSingleton<Search.SearchResults.SortStatePersistence>();
        services.AddSetting(Search.Filters.FilterSettings.RestoreOnStart);

        // Crash reports and diagnostics (E19-S08).
        services.TryAddSingleton<Diagnostics.RedactionContextSource>();
        services.TryAddSingleton<Diagnostics.DiagnosticsReportBuilder>();
        services.AddSetting(Diagnostics.DiagnosticsSettings.OfferCrashReport);

        // Auto-update (E19-S05): the checks and downloads; the desktop head provides the IAppUpdater.
        services.TryAddSingleton<Updates.UpdateService>();
        services.TryAddSingleton<Infrastructure.Abstractions.Updates.IAppUpdater, Updates.UnavailableAppUpdater>();
        services.TryAddSingleton<Models.DownloadModel.ModelDownloadActivity>();
        services.AddSetting(Updates.UpdateSettings.CheckAutomatically);
        services.AddSetting(Updates.UpdateSettings.Channel);
        services.TryAddSingleton<Libraries.LeaveLibrary.LibraryWorkRegistry>();
        services.TryAddSingleton<Libraries.ScheduledBackups.RestoreChoice>();
        services.TryAddSingleton<Libraries.BackUpLibrary.RunningBackups>();
        services.TryAddTransient<Libraries.ScheduledBackups.AutomaticBackupPruner>();
        services.TryAddSingleton<Libraries.LeaveLibrary.LibrarySwitcher>();
        services.TryAddSingleton<Libraries.CheckFolderAvailability.FolderStatusChanges>();
        services.TryAddSingleton<Libraries.CheckFolderAvailability.FolderAvailabilityMonitor>();
        services.TryAddSingleton<Monitoring.MonitoringPause>();
        services.TryAddSingleton<Monitoring.MonitoringTally>();
        services.AddSetting(Monitoring.MonitoringSettings.NotifyThreshold);
        services.TryAddSingleton<Monitoring.FolderWatchManager>();
        services.TryAddSingleton<Monitoring.ChangeProcessing.HeldDeletes>();
        services.TryAddSingleton<Monitoring.ChangeProcessing.ChangeProcessor>();
        services.AddSetting(Monitoring.MonitoringSettings.IgnorePatterns);
        services.AddSetting(Monitoring.MonitoringSettings.PollIntervalMinutes);
        services.TryAddSingleton<Monitoring.FolderLocations>();
        services.TryAddSingleton<Monitoring.FolderPoller>();
        services.TryAddSingleton<Monitoring.QuickSyncStarter>();
        services.TryAddSingleton<Monitoring.ReconnectCatchUp>();
        services.AddSetting(KnownSettings.QuickSyncOnOpen);
        services.AddSetting(KnownSettings.MonitoringEnabled);
        services.AddSetting(KnownSettings.SidecarsEnabled);
        services.AddSetting(KnownSettings.ReadsSidecars);
        services.AddSetting(KnownSettings.ConfidenceThreshold);
        services.TryAddSingleton<LibraryItemsSource>();
        services.TryAddSingleton<Metadata.UndoBulkEdit.BulkUndoStore>();
        services.TryAddSingleton<Review.UndoReviewAction.ReviewUndoStack>();
        services.TryAddSingleton<Activity.ActivityChanges>();
        services.TryAddSingleton<Activity.ActivityJobRecorder>();
        services.AddSingleton<IProcessingStopHandler>(provider => provider.GetRequiredService<Activity.ActivityJobRecorder>());
        services.TryAddSingleton<Pairs.ItemPairUpdater>();
        services.TryAddSingleton<Pairs.ItemPairMaintainer>();
        services.TryAddSingleton<Sidecars.SidecarFolderWriter>();
        services.TryAddSingleton<Sidecars.SidecarImporter>();
        services.TryAddSingleton<Sidecars.SidecarSynchronizer>();
        services.TryAddSingleton<Duplicates.Visual.VisualDuplicateDetector>();
        services.TryAddSingleton<Duplicates.DuplicateGroupMaintainer>();
        services.TryAddSingleton<Embeddings.ItemEmbeddingAnalyzer>();
        services.TryAddSingleton<Embeddings.SemanticQueryEncoder>();
        services.TryAddSingleton<Embeddings.EmbeddingModelMigration>();
        services.TryAddSingleton<Search.SearchResults.SearchResultSource>();
        services.TryAddSingleton<SavedSearches.SavedSearchConverter>();
        services.TryAddSingleton<IMediaResultSource>(provider => provider.GetRequiredService<Search.SearchResults.SearchResultSource>());
        services.TryAddSingleton<Search.FindSimilar.AnalyzeNow>();
        services.TryAddSingleton<Search.History.SearchHistoryRecorder>();
        services.AddSetting(KnownSettings.InformationalNotifications);
        services.AddSetting(KnownSettings.WindowsNotifications);
        services.AddSetting(KnownSettings.CloseWindow);
        services.AddSetting(KnownSettings.QuitWhenDone);
        services.AddSetting(KnownSettings.VideoPlayer);
        services.AddSetting(KnownSettings.VideoPlayerPath);
        services.AddSetting(KnownSettings.VideoPlayerName);
        services.AddSetting(KnownSettings.VideoPlayerArguments);
        services.AddSetting(KnownSettings.OpenAiCompatibleEndpoint);
        services.AddSetting(KnownSettings.AnalyzeAutomatically);
        services.TryAddSingleton<Analysis.AutoAnalyze.AutoAnalyzeBatcher>();
        services.AddSingleton<IProcessingStopHandler>(provider => provider.GetRequiredService<Analysis.AutoAnalyze.AutoAnalyzeBatcher>());
        services.AddSetting(KnownSettings.RetainedPreviousRuns);
        services.AddSetting(KeyframeSettings.DetectScenes);
        services.AddSetting(KeyframeSettings.MaxVideoFrames);
        services.TryAddSingleton<Analysis.Keyframes.VideoFrameLimitHistory>();
        services.AddSetting(KeyframeSettings.FullDetectionMinutes);
        services.AddSetting(Libraries.OpenLibrary.LibraryStartupSettings.OpenLastLibrary);
        services.AddSetting(Libraries.OpenLibrary.LibraryStartupSettings.StartOnDashboard);

        // Model tier from the hardware (E19-S03-T04).
        services.TryAddSingleton<Models.ModelTierAdvisor>();

        services.TryAddSingleton<FullHashJobs>();
        services.TryAddSingleton<FolderScanGate>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, DiscoverStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, FingerprintStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, MediaStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, ContentHashStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, RemoveFolderStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, Exclusions.ExclusionCleanupStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, Duplicates.DetectDuplicates.DuplicateReconcileStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, Duplicates.DetectDuplicates.VisualReconcileStage>());
        services.TryAddSingleton<MoveDetector>();
        services.TryAddSingleton<Reconciler>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, ReconcileStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, RescanCheckStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, RefreshMediaStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, Monitoring.ChangeProcessing.ApplyChangesStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, Maintenance.RegenerateThumbnails.RegenerateThumbnailStage>());

        // Library package export (E07-S08-T01).
        services.TryAddSingleton<LibraryPackages.PackageExports>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, LibraryPackages.ExportPackage.ExportPackageStage>());

        // Library package import (E07-S09-T03).
        services.TryAddSingleton<LibraryPackages.PackageImports>();
        services.TryAddSingleton<CustomFields.CustomFieldChanges>();
        services.TryAddSingleton<Libraries.RestoreLibrary.KeptLibraryCleanup>();
        services.TryAddSingleton<Libraries.RestoreLibrary.LibraryRestorer>();
        services.TryAddSingleton<LibraryPackages.ImportPackage.PackageItemMatcher>();
        services.TryAddSingleton<LibraryPackages.ImportPackage.PackageMergeSupport>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, LibraryPackages.ImportPackage.ImportPackageStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, Maintenance.RedoVideos.RedoVideoStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, Maintenance.RedoPictures.RedoPictureStage>());
        services.TryAddSingleton<Maintenance.RedoOnDecoderAvailable>();
        services.TryAddSingleton<Tags.TagNormalizer>();
        services.TryAddSingleton<Tags.Operations.TagOperationQueue>();
        services.TryAddSingleton<Metadata.History.Pruning.MetadataHistoryPruner>();
        services.TryAddSingleton<Tags.Operations.TagOperationRequests>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, Tags.Operations.TagOperationStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, Analysis.Pipeline.AnalysisStage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionClassifier, ImportExceptionClassifier>());
        return services;
    }
}
