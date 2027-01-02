using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Browser.Previews;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Commands.Palette;
using MediaFileClassifier.Ui.CustomFields;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Duplicates;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Libraries.Statistics;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.Ui.Models;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Rescan;
using MediaFileClassifier.Ui.SavedSearches;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Activity;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.StatusBar;
using MediaFileClassifier.Ui.Theming;
using MediaFileClassifier.Ui.Toolbar;
using MediaFileClassifier.Ui.ViewModels.CustomFields;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Analysis;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.ViewModels.Hardware;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.Ui.ViewModels.Models;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.ViewModels.Activity;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.Ui.ViewModels.Tags;
using MediaFileClassifier.Ui.ViewModels.Processing;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.Ui.Views.CustomFields;
using MediaFileClassifier.Ui.Views;
using MediaFileClassifier.Ui.Views.Analysis;
using MediaFileClassifier.Ui.Views.Browser;
using MediaFileClassifier.Ui.Views.Collections;
using MediaFileClassifier.Ui.Views.Details;
using MediaFileClassifier.Ui.Views.Hardware;
using MediaFileClassifier.Ui.Views.Libraries;
using MediaFileClassifier.Ui.Views.Models;
using MediaFileClassifier.Ui.Views.Navigation;
using MediaFileClassifier.Ui.Views.Activity;
using MediaFileClassifier.Ui.Views.Duplicates;
using MediaFileClassifier.Ui.Views.Tags;
using MediaFileClassifier.Ui.Views.Processing;
using MediaFileClassifier.Ui.Views.Review;
using MediaFileClassifier.Ui.Views.SavedSearches;
using MediaFileClassifier.Ui.Views.Search;
using MediaFileClassifier.Ui.Views.Settings;
using MediaFileClassifier.Ui.Views.Toolbar;
using MediaFileClassifier.UseCases.Analysis.Keyframes;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.UseCases.Search.FindSimilar;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui;

/// <summary>
/// Registers the shared UI: windows, view models, the view locator, the localizer, the theme, the commands and the settings window.
/// </summary>
public static class UiModule
{
    /// <summary>
    /// Adds the shared UI services.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddUi(this IServiceCollection services)
    {
        services.AddSingleton(new ViewLocator()
            .Register<SettingsViewModel, SettingsView>()
            .Register<CloseQuestionViewModel, CloseQuestionView>()
            .Register<QuitUndoViewModel, QuitUndoView>()
            .Register<NotificationBellViewModel, Views.Notifications.NotificationBellView>()
            .Register<About.AboutViewModel, AboutView>()
            .Register<Diagnostics.CrashReportViewModel, CrashReportView>()
            .Register<Updates.UpdateViewModel, UpdateView>()
            .Register<Updates.UpdatesVersionSectionViewModel, Views.Settings.UpdatesVersionSectionView>()
            .Register<Updates.UpdatesStatusSectionViewModel, Views.Settings.UpdatesStatusSectionView>()
            .Register<RemoveItemsConfirmationViewModel, RemoveItemsConfirmationView>()
            .Register<ViewModels.Export.ExportMetadataViewModel, Views.Export.ExportMetadataView>()
            .Register<ViewModels.Backups.BackUpLibraryViewModel, Views.Backups.BackUpLibraryView>()
            .Register<ViewModels.Backups.RestoreLibraryViewModel, Views.Backups.RestoreLibraryView>()
            .Register<ViewModels.Backups.RestoreAsNewLibraryViewModel, Views.Backups.RestoreAsNewLibraryView>()
            .Register<ViewModels.Import.ImportMetadataViewModel, Views.Import.ImportMetadataView>()
            .Register<ViewModels.Import.ImportReportViewModel, Views.Import.ImportReportView>()
            .Register<ViewModels.Import.UndoImportViewModel, Views.Import.UndoImportView>()
            .Register<CollectionNameViewModel, CollectionNameView>()
            .Register<SavedSearchNameViewModel, SavedSearchNameView>()
            .Register<DeleteSavedSearchViewModel, DeleteSavedSearchView>()
            .Register<SaveSearchButtonViewModel, SaveSearchButtonView>()
            .Register<DeleteCollectionViewModel, DeleteCollectionView>()
            .Register<CollectionPickerViewModel, CollectionPickerView>()
            .Register<MoveCollectionViewModel, MoveCollectionView>()
            .Register<UnsavedChangesViewModel, UnsavedChangesView>()
            .Register<WelcomeViewModel, WelcomeView>()
            .Register<ViewModels.Setup.SetupWizardViewModel, Views.Setup.SetupWizardView>()
            .Register<ViewModels.Setup.RunSetupAgainViewModel, Views.Setup.RunSetupAgainView>()
            .Register<CreateLibraryViewModel, CreateLibraryView>()
            .Register<ThumbnailGridViewModel, ThumbnailGridView>()
            .Register<IndexedFoldersViewModel, IndexedFoldersView>()
            .Register<ExcludedItemsViewModel, ExcludedItemsView>()
            .Register<CustomFieldsViewModel, CustomFieldsView>()
            .Register<DeleteFieldQuestionViewModel, DeleteFieldQuestionView>()
            .Register<DeleteChoiceQuestionViewModel, DeleteChoiceQuestionView>()
            .Register<LibraryInfoViewModel, LibraryInfoView>()
            .Register<ProcessingPanelViewModel, ProcessingPanelView>()
            .Register<ActivityLogViewModel, ActivityLogView>()
            .Register<ViewModels.Guide.GuideViewModel, Views.Guide.GuideView>()
            .Register<DuplicatesViewModel, DuplicatesView>()
            .Register<TagsViewModel, TagsView>()
            .Register<ViewModels.Dashboard.DashboardViewModel, Views.Dashboard.DashboardView>()
            .Register<ViewModels.Dashboard.DateChartViewModel, Views.Dashboard.DateChartView>()
            .Register<ViewModels.Dashboard.RecentActivityViewModel, Views.Dashboard.RecentActivityView>()
            .Register<RenameTagDialogViewModel, RenameTagDialogView>()
            .Register<MergeTagsDialogViewModel, MergeTagsDialogView>()
            .Register<DeleteTagsDialogViewModel, DeleteTagsDialogView>()
            .Register<AddTagRuleDialogViewModel, AddTagRuleDialogView>()
            .Register<UndoTagDialogViewModel, UndoTagDialogView>()
            .Register<ReviewPageViewModel, ReviewPageView>()
            .Register<ResolveGroupDialogViewModel, ResolveGroupDialogView>()
            .Register<BulkResolveDialogViewModel, BulkResolveDialogView>()
            .Register<TrashReportViewModel, TrashReportView>()
            .Register<RunComparisonViewModel, RunComparisonView>()
            .Register<SingleReviewViewModel, SingleReviewView>()
            .Register<ReviewGridViewModel, ReviewGridView>()
            .Register<AcceptPageConfirmationViewModel, AcceptPageConfirmationView>()
            .Register<NavigationPanelViewModel, NavigationPanelView>()
            .Register<DetailsPanelViewModel, DetailsPanelView>()
            .Register<ViewModels.Viewer.ViewerViewModel, Views.Viewer.ViewerView>()
            .Register<ToolbarViewModel, ToolbarView>()
            .Register<ThumbnailSizeViewModel, ThumbnailSizeView>()
            .Register<SearchBarViewModel, SearchBarView>()
            .Register<SearchPopupViewModel, SearchPopupHostView>()
            .Register<SearchSettingsSectionViewModel, SearchSettingsSectionView>()
            .Register<AppDataSectionViewModel, AppDataSectionView>()
            .Register<RemoveAppDataConfirmationViewModel, RemoveAppDataConfirmationView>()
            .Register<ModelManagementViewModel, ModelManagementView>()
            .Register<HardwareSettingsViewModel, HardwareSettingsView>()
            .Register<AnalysisProfileViewModel, AnalysisProfileView>()
            .Register<EndpointsViewModel, EndpointsView>()
            .Register<LibraryInformationSectionViewModel, LibraryInformationSectionView>()
            .Register<LibraryHistorySectionViewModel, LibraryHistorySectionView>()
            .Register<LibraryMaintenanceSectionViewModel, LibraryMaintenanceSectionView>()
            .Register<LibraryBackupsSectionViewModel, LibraryBackupsSectionView>()
            .Register<LibraryFoldersSectionViewModel, LibraryEmbeddedSectionView>()
            .Register<LibraryExcludedItemsSectionViewModel, LibraryEmbeddedSectionView>()
            .Register<PowerScheduleSettingsViewModel, PowerScheduleSettingsView>()
            .Register<MaxVideoFramesSettingViewModel, MaxVideoFramesSettingView>()
            .Register<VideoPlayerSettingViewModel, VideoPlayerSettingView>());
        services.AddSingleton(Localizer.Current);
        services.AddSingleton<ThemeService>();
        services.AddSetting(ThemeService.ThemeSetting);
        services.AddSetting(BrowserSettings.ShowFileNames);
        // Notifications (E15-S01): anything can raise a toast through INotificationService.
        services.AddSingleton<NotificationHistory>();
        services.AddSingleton<INotificationHistory>(provider => provider.GetRequiredService<NotificationHistory>());
        services.AddSingleton<NotificationActionRunner>();
        services.AddSingleton<NotificationService>();

        // Notifications of the operating system (E15-S03-T02). The desktop head registers the real service before this.
        services.TryAddSingleton<ISystemNotifications, NoSystemNotifications>();
        services.AddSingleton<WindowPresence>();
        services.TryAddSingleton<IAppPresence>(provider => provider.GetRequiredService<WindowPresence>());
        services.AddSingleton<SystemNotificationRouter>();
        services.AddSingleton<SystemNotificationClicks>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingStatus, WindowsNotificationsStatus>());
        services.AddSingleton<INotificationService>(provider => provider.GetRequiredService<NotificationService>());
        services.AddSingleton<JobNotifications>();

        // The notification history's bell and panel (E15-S02-T02).
        services.AddSingleton<NotificationPanelState>();
        services.AddSingleton<NotificationBellViewModel>();
        services.AddSingleton<NotificationPanelViewModel>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, NotificationCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, NotificationBellSegment>());
        services.AddSingleton<ToastHostViewModel>();
        services.AddSingleton<ShellLayout>();
        services.AddSingleton<ShellRegions>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<LayoutStore>();

        // Commands (E13-S05). Commands follow the capability flags that AddInfrastructure registers.
        services.TryAddSingleton<ICapabilityGate, CapabilityServiceGate>();
        services.TryAddSingleton<IFolderLauncher, AvaloniaFolderLauncher>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, ShellCommands>());
        services.AddSingleton<CommandRegistry>();
        services.AddSingleton<MainMenuViewModel>();

        services.AddSingleton<QuitGuard>();
        services.AddSingleton<Shell.Tray.TrayStatus>();
        services.AddSingleton<Shell.Tray.RemainingWork>();
        services.AddSingleton<Shell.Tray.HiddenWork>();
        services.AddSingleton<Shell.Tray.WindowTray>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingStatus, Shell.Tray.QuitWhenDoneStatus>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Shell.Tray.ICopyRequestHandler, Shell.Tray.HiddenSinceRequest>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Shell.Tray.ICopyRequestHandler, Shell.Tray.ShowHiddenWindowRequest>());
        // Settings window (E17-S01).
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<SettingsWindowPresenter>();

        // "Open in player" (E14-S10); the settings window is made only when its message's button is pressed.
        services.TryAddSingleton(provider => new Lazy<SettingsWindowPresenter>(provider.GetRequiredService<SettingsWindowPresenter>));
        services.TryAddSingleton<Playback.VideoPlayerLauncher>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, SettingsCommands>());

        // Power and schedule (E05-S06): the settings draw themselves as one group after the jobs at once.
        services.AddSingleton(provider => new ProcessingLimitStatus(
            provider.GetService<IProcessingLimits>(),
            provider.GetService<IJobSystem>(),
            provider.GetService<IJobProgress>() is null ? null : provider.GetService<ProgressFeed>(),
            provider.GetService<TimeProvider>(),
            power: provider.GetService<IPowerStatus>(),
            settings: provider.GetService<ISettingsStore>()));
        services.AddSingleton<HeldAnalysisNotifier>();
        SettingDefinition[] throttling =
        [
            ThrottlingSettings.OnBattery, ThrottlingSettings.WhileInUse, ThrottlingSettings.InputCounts, ThrottlingSettings.FullScreenCounts,
            ThrottlingSettings.FullSpeedAfter, ThrottlingSettings.ScheduleOn, ThrottlingSettings.ScheduleFrom, ThrottlingSettings.ScheduleTo,
        ];
        foreach (var setting in throttling)
        {
            services.AddSetting(setting);
        }

        services.AddSingleton<PowerScheduleSettingsViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Processing, "PowerSchedule_Heading", provider.GetRequiredService<PowerScheduleSettingsViewModel>)
        {
            Order = ThrottlingSettings.OnBattery.Order,
            Settings = throttling,
        });

        // Most frames per video (MFC-1246): a number with "No limit" and notes, so it is drawn by hand.
        services.AddSingleton<MaxVideoFramesSettingViewModel>();
        services.AddSingleton(provider =>
        {
            // Created with the settings window, so a reset of all settings is recorded too.
            provider.GetService<VideoFrameLimitHistory>();
            return new CustomSettingsSection(
                SettingCategories.Processing, "Setting_MaxVideoFrames", provider.GetRequiredService<MaxVideoFramesSettingViewModel>)
            {
                Order = KeyframeSettings.MaxVideoFrames.Order,
                Settings = [KeyframeSettings.MaxVideoFrames],
            };
        });

        // The video player (E14-S10): a list, a program and arguments, so it is drawn by hand.
        services.AddSingleton<VideoPlayerSettingViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.General, "Setting_VideoPlayer", provider.GetRequiredService<VideoPlayerSettingViewModel>)
        {
            Order = KnownSettings.VideoPlayer.Order,
            Settings = [KnownSettings.VideoPlayer, KnownSettings.VideoPlayerPath, KnownSettings.VideoPlayerName, KnownSettings.VideoPlayerArguments],
        });

        // App data (MFC-865, D832): the last section of General, after every generated setting.
        services.TryAddSingleton<IAppExit, AppExit>();
        services.TryAddSingleton<IRemoveAppDataDialog, RemoveAppDataDialog>();
        services.AddSingleton<AppDataSectionViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.General, "AppData_Heading", provider.GetRequiredService<AppDataSectionViewModel>) { Order = 10000 });

        // Libraries (E02).
        services.AddTransient<CreateLibraryViewModel>();
        services.AddSingleton<Func<CreateLibraryViewModel>>(provider => provider.GetRequiredService<CreateLibraryViewModel>);
        services.AddTransient<IndexedFoldersViewModel>();
        services.AddSingleton<Func<IndexedFoldersViewModel>>(provider => provider.GetRequiredService<IndexedFoldersViewModel>);
        services.AddTransient<ExcludedItemsViewModel>();
        services.AddSingleton<Func<ExcludedItemsViewModel>>(provider => provider.GetRequiredService<ExcludedItemsViewModel>);
        services.AddTransient<CustomFieldsViewModel>();
        services.AddSingleton<Func<CustomFieldsViewModel>>(provider => provider.GetRequiredService<CustomFieldsViewModel>);
        services.TryAddSingleton<ICustomFieldDialogs, CustomFieldDialogs>();
        services.TryAddSingleton<CustomFieldItemsNavigator>();
        services.AddTransient<DeleteLibraryViewModel>();
        services.AddSingleton<Func<DeleteLibraryViewModel>>(provider => provider.GetRequiredService<DeleteLibraryViewModel>);
        services.AddSingleton<LeaveLibraryGuard>();
        services.AddSingleton<LibrarySwitchNotices>();
        services.AddSingleton<LibrarySwitcherViewModel>();
        services.AddSingleton(provider => new Lazy<LibrarySwitcherViewModel>(provider.GetRequiredService<LibrarySwitcherViewModel>));
        services.AddSingleton(provider => new Lazy<LibrarySwitchNotices>(provider.GetRequiredService<LibrarySwitchNotices>));
        services.AddSingleton(provider => new Lazy<LibraryOpener>(provider.GetRequiredService<LibraryOpener>));
        services.AddSingleton(provider => new Lazy<CommandRegistry>(provider.GetRequiredService<CommandRegistry>));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, LibrarySwitcherCommands>());
        services.AddSingleton<LibraryDialogs>();
        services.TryAddSingleton<IModelDialogs, ModelDialogs>();
        services.AddSingleton<ModelBannerViewModel>();

        // Model and hardware settings (E17-S08): sections of AI & Models.
        services.AddSingleton<ModelManagementViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.AiModels, "Models_Heading", provider.GetRequiredService<ModelManagementViewModel>) { Order = 1000 });
        services.AddSingleton<HardwareSettingsViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.AiModels, "Hardware_Heading", provider.GetRequiredService<HardwareSettingsViewModel>) { Order = 1100 });

        // Analysis profile and endpoints (E17-S02): more sections of AI & Models.
        services.AddSingleton<AnalysisProfileViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.AiModels, "Profile_Heading", provider.GetRequiredService<AnalysisProfileViewModel>) { Order = 1200 });
        services.AddSingleton<EndpointsViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.AiModels, "Endpoints_Heading", provider.GetRequiredService<EndpointsViewModel>) { Order = 1300 });

        // The Library category (E17-S04): sections that host the library views and commands.
        services.AddSingleton<LibraryInformationSectionViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Library, "LibrarySection_InformationHeading", provider.GetRequiredService<LibraryInformationSectionViewModel>) { Order = 10 });
        services.AddSingleton<LibraryFoldersSectionViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Library, "LibrarySection_FoldersHeading", provider.GetRequiredService<LibraryFoldersSectionViewModel>) { Order = 20 });
        services.AddSingleton<LibraryBackupsSectionViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Library, "LibrarySection_BackupsHeading", provider.GetRequiredService<LibraryBackupsSectionViewModel>) { Order = 350 });
        services.AddSingleton(provider => new LibraryHistorySectionViewModel(
            provider.GetRequiredService<ILibrarySession>(),
            provider.GetRequiredService<ISender>(),
            provider.GetRequiredService<Localizer>(),
            () =>
            {
                // Deleting history sends no notification: the History tab and the Tags page read it again.
                provider.GetRequiredService<DetailsPanelViewModel>().History?.OnChanged(null);
                provider.GetRequiredService<TagsViewModel>().ReloadAfterHistoryRemoved();
            }));
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Library, "History_Settings_Heading", provider.GetRequiredService<LibraryHistorySectionViewModel>) { Order = 360 });
        services.AddSingleton<LibraryMaintenanceSectionViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Library, "LibrarySection_MaintenanceHeading", provider.GetRequiredService<LibraryMaintenanceSectionViewModel>) { Order = 300 });
        services.AddSingleton<LibraryExcludedItemsSectionViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Library, "LibrarySection_ExcludedHeading", provider.GetRequiredService<LibraryExcludedItemsSectionViewModel>) { Order = 400 });

        // Navigation panel (E13-S02). Features add sections through INavigationContributor.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<INavigationContributor, LibraryNavigation>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<INavigationContributor, CollectionNavigation>());

        // Saved searches (E09-S09-T03): after Collections, with live counts.
        services.AddSingleton(provider => new SavedSearchNavigation(
            provider.GetRequiredService<ISender>(),
            provider.GetRequiredService<SavedSearchManager>(),
            provider.GetRequiredService<Localizer>(),
            provider.GetService<ISettingsStore>(),
            provider.GetRequiredService<BrowserNavigator>(),
            provider.GetService<IThumbnailCache>() is null ? null : provider.GetRequiredService<ThumbnailLoader>(),
            provider.GetService<SearchResultSource>() is null ? null : () => provider.GetRequiredService<SearchResultSource>().Capture(),
            provider.GetRequiredService<NavigationPanelViewModel>,
            provider.GetService<ILibrarySession>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetService<ILogger<SavedSearchNavigation>>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<INavigationContributor, SavedSearchNavigation>(provider => provider.GetRequiredService<SavedSearchNavigation>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<INavigationContributor, FolderNavigation>());
        services.TryAddSingleton<ICollectionDialogs, CollectionDialogs>();
        services.AddSingleton<CollectionManager>();
        services.AddSingleton<CollectionMembership>();
        services.AddSingleton<CollectionOrdering>();
        services.TryAddSingleton<ICoverImagePicker, AvaloniaCoverImagePicker>();

        // Without thumbnails or a cover store (some test containers) there are no covers: the icons stay.
        services.AddSingleton(provider => provider.GetService<IThumbnailCache>() is null || provider.GetService<ICollectionCoverStore>() is null
            ? null!
            : ActivatorUtilities.CreateInstance<CollectionCovers>(provider));
        services.AddSingleton<CollectionHeaderViewModel>();
        services.AddSingleton<Func<CollectionHeaderViewModel>>(provider => provider.GetRequiredService<CollectionHeaderViewModel>);
        services.AddSingleton<CollectionMover>();
        services.AddSingleton<DetailsCollectionsViewModel>();
        services.AddSingleton<Func<DetailsCollectionsViewModel>>(provider => provider.GetRequiredService<DetailsCollectionsViewModel>);
        services.AddSingleton<NavigationPanelViewModel>();
        services.AddSingleton<LibraryOpener>();
        services.AddSingleton<WelcomeViewModel>();

        // First-run setup wizard (E19-S07): Help › Setup wizard… and Settings › AI & Models › Run setup again.
        services.AddSingleton<Setup.SetupWizardHost>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, Setup.SetupCommands>());
        services.AddSingleton<ViewModels.Setup.RunSetupAgainViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.AiModels, "Setting_SetupWizard_Heading", provider.GetRequiredService<ViewModels.Setup.RunSetupAgainViewModel>) { Order = 1200 });
        services.AddSingleton<LibraryShell>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, LibraryCommands>());
        services.TryAddSingleton<FileImporter>();
        services.TryAddSingleton(provider => new DropImportViewModel(
            provider.GetRequiredService<FileImporter>().ImportQuietlyAsync,
            provider.GetRequiredService<LibraryDialogs>().AddDroppedFoldersAsync,
            provider.GetRequiredService<INotificationService>(),
            provider.GetRequiredService<Localizer>(),
            provider.GetService<ILibrarySession>(),
            provider.GetService<LibraryOpener>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, ExcludedItemsCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, CustomFieldCommands>());
        services.AddSingleton<PendingReviewCount>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, ReviewCommands>());
        services.AddSingleton<RescanRunner>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, RescanCommands>());

        // Library maintenance (E02-S06).
        services.AddSingleton<MaintenanceRunner>();
        services.TryAddSingleton<MaintenanceDialogs>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, MaintenanceCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, MaintenanceStatusSegment>());
        AddBackups(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, RetryCommands>());
        services.TryAddSingleton<IAnalysisDialogs, AnalysisDialogs>();
        services.TryAddSingleton<AnalysisRunner>();
        services.TryAddSingleton<LongVideoQuestion>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, AnalysisCommands>());

        // Media browser (E14-S01).
        services.AddSingleton<ThumbnailBitmapCache>();
        services.AddSingleton<ThumbnailLoader>();
        services.AddSingleton<UnsavedChangesGuard>();
        services.AddSingleton(provider => new SelectionModel(provider.GetRequiredService<IMediaResultSource>)
        {
            ConfirmChange = provider.GetRequiredService<UnsavedChangesGuard>().ConfirmLeaveAsync,
        });
        services.AddSingleton<ThumbnailGridViewModel>();
        services.AddSingleton<Func<ThumbnailGridViewModel>>(provider => provider.GetRequiredService<ThumbnailGridViewModel>);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, BrowserCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, ItemCommands>());

        // Favorites (E11-S01): one command instance that is also a contributor, and the handler that updates the views.
        services.AddSingleton<ICommandContributor, MetadataEditorCommands>();
        services.TryAddSingleton<FavoriteCommands>();
        services.AddSingleton<ICommandContributor>(provider => provider.GetRequiredService<FavoriteCommands>());

        // Remove from library (E02-S10-T03).
        services.TryAddSingleton<IRemoveItemsDialog, RemoveItemsDialog>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, RemoveItemsCommands>());
        services.AddSetting(RemoveItemsCommands.AskBeforeRemoving);

        // Export metadata (E07-S08-T02): one dialog behind four doors, and one runner that follows the export job.
        services.TryAddSingleton<Export.IDriveSpace, Export.DriveInfoSpace>();
        services.TryAddSingleton<Export.MetadataExportRunner>();
        services.AddTransient<ViewModels.Export.ExportMetadataViewModel>();
        services.TryAddSingleton<Export.IExportMetadataDialog>(provider => new Export.ExportMetadataDialog(
            provider.GetRequiredService<ViewModels.Export.ExportMetadataViewModel>,
            provider.GetRequiredService<Localizer>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, Export.ExportMetadataCommands>());

        // Import metadata (E07-S09): the dialog, and the runner that follows the import job.
        services.TryAddSingleton<Import.MetadataImportRunner>();
        services.TryAddSingleton<Import.IImportReportLibrary, Import.ImportReportLibrary>();
        services.AddSingleton(provider => ActivatorUtilities.CreateInstance<ViewModels.Import.ImportReportContext>(provider));
        services.AddSingleton(provider =>
        {
            // The footer's buttons; both open on demand, so their windows aren't built with the page.
            var page = ActivatorUtilities.CreateInstance<ViewModels.Import.ImportReportViewModel>(provider);
            page.Undo = () => _ = provider.GetRequiredService<Import.IUndoImportDialog>().ShowAsync();
            page.OpenQueue = () => provider.GetRequiredService<Processing.ProcessingPanelPresenter>().Show();
            page.OpenModels = () => provider.GetRequiredService<Settings.SettingsWindowPresenter>().Show(SettingCategories.AiModels);
            return page;
        });
        services.AddTransient(provider => ActivatorUtilities.CreateInstance<ViewModels.Import.ImportMetadataViewModel>(
            provider,
            (Func<Commands.CommandRegistry>)provider.GetRequiredService<Commands.CommandRegistry>));
        services.AddTransient<ViewModels.Import.UndoImportViewModel>();
        services.TryAddSingleton<Import.IUndoImportDialog>(provider => new Import.UndoImportDialog(
            provider.GetRequiredService<ViewModels.Import.UndoImportViewModel>,
            provider.GetRequiredService<Localization.Localizer>(),
            provider.GetService<Editing.UnsavedChangesGuard>(),
            provider.GetService<UseCases.Libraries.LeaveLibrary.LibraryWorkRegistry>()));
        services.TryAddSingleton<Import.IImportMetadataDialog>(provider => new Import.ImportMetadataDialog(
            provider.GetRequiredService<ViewModels.Import.ImportMetadataViewModel>,
            provider.GetRequiredService<Localization.Localizer>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, Import.ImportMetadataCommands>());
        services.AddSetting(SavedSearchNavigation.ShowCounts);
        services.AddSingleton<Func<DetailsPanelViewModel>>(provider => provider.GetRequiredService<DetailsPanelViewModel>);
        services.AddSingleton<MediatR.INotificationHandler<UseCases.Metadata.ItemsMetadataChanged>, MetadataChangeHandler>();
        services.AddSingleton<MediatR.INotificationHandler<UseCases.CustomFields.CustomFieldsChanged>, MetadataChangeHandler>();
        services.AddSingleton<MediatR.INotificationHandler<UseCases.Collections.CollectionsChanged>, CollectionChangeHandler>();
        services.AddSingleton<MediatR.INotificationHandler<UseCases.Sidecars.SidecarsSynchronized>, Sidecars.SidecarProblemNotifier>();
        services.TryAddSingleton<ITextClipboard, AvaloniaTextClipboard>();
        services.AddSingleton<BrowserContextMenu>();

        // Preview and details panel (E14-S05). Enter and double-click in the grid show the item there.
        services.AddSingleton<PreviewLoader>();

        // Hover previews in the grid (E14-S09); the video flip-book is another source.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHoverPreviewSource, AnimatedImagePreviewSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHoverPreviewSource, KeyframeFlipBookSource>(provider => new KeyframeFlipBookSource(
            provider.GetRequiredService<ISender>(),
            provider.GetService<IKeyframeThumbnails>() is null ? null : provider.GetRequiredService<KeyframePictureLoader>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetService<ILogger<KeyframeFlipBookSource>>())));
        services.AddSetting(BrowserSettings.HoverPreviews);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingStatus, HoverPreviewStatus>());
        services.TryAddSingleton<HoverPreviewController>();
        services.AddSingleton(provider => new VideoPlayerViewModel(
            provider.GetService<IMediaPreviewPlayerFactory>(),
            provider.GetService<ISender>(),
            provider.GetService<ICapabilityGate>(),
            provider.GetRequiredService<ShellLayout>(),
            provider.GetRequiredService<Localizer>(),
            provider.GetService<ILogger<VideoPlayerViewModel>>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<KeyframePictureLoader>();
        services.AddSingleton(provider => new KeyframeStripViewModel(
            provider.GetService<ISender>(),
            provider.GetService<IKeyframeThumbnails>() is null ? null : provider.GetRequiredService<KeyframePictureLoader>(),
            provider.GetService<ITextClipboard>(),
            provider.GetRequiredService<Localizer>(),
            provider.GetService<ILogger<KeyframeStripViewModel>>()));
        services.AddSingleton<TranscriptTabViewModel>();
        services.AddSingleton<PairedFilesViewModel>();
        services.AddSingleton<HistoryTabViewModel>();
        services.AddSingleton<DetailsPanelViewModel>();
        AddViewer(services);
        services.AddSingleton<IItemOpener>(provider => new Search.History.RecordingItemOpener(
            new Viewer.ItemOpener(provider.GetRequiredService<DetailsPanelViewModel>(), provider.GetRequiredService<ViewModels.Viewer.ViewerViewModel>),
            provider.GetRequiredService<UseCases.Search.History.SearchHistoryRecorder>()));

        // Shortcuts (E16-S01): one keymap, bound to physical keys.
        services.AddSingleton<CommandPaletteState>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, PaletteCommands>());
        services.AddSingleton<CommandPaletteViewModel>();
        services.AddSingleton<ShortcutReferenceState>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, ShortcutCommands>());
        services.AddSingleton<Keymap>();
        services.AddSingleton<ShortcutHandler>();
        services.AddSingleton<ShortcutReferenceViewModel>();
        services.TryAddSingleton<IKeyboardLayout, QwertyKeyboardLayout>();

        // About (MFC-1023).
        services.AddSingleton<About.AboutState>();
        services.AddSingleton(About.AppVersion.Current);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, About.AboutCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, Guide.GuideCommands>());
        services.AddSingleton<About.AboutViewModel>();

        // Crash reports and Copy diagnostics (E19-S08).
        services.TryAddSingleton<ILinkLauncher, AvaloniaLinkLauncher>();
        services.TryAddSingleton<ITextFileSaver, AvaloniaTextFileSaver>();
        services.AddSingleton<Diagnostics.CrashReportViewModel>();
        services.AddSingleton<Diagnostics.CrashReportPresenter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, Diagnostics.DiagnosticsCommands>());

        // Auto-update (E19-S05): the card, Help items, status segment, toasts and Settings › Updates.
        services.AddSingleton(provider => ActivatorUtilities.CreateInstance<Updates.UpdateRestart>(provider, (Func<IAppExit>)(() => provider.GetRequiredService<IAppExit>())));
        services.AddSingleton<Updates.UpdateViewModel>();
        services.AddSingleton<Updates.UpdatePresenter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, Updates.UpdateCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, Updates.UpdateStatusSegment>());
        services.AddSingleton<Updates.UpdatesVersionSectionViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Updates, "Updates_VersionHeading", provider.GetRequiredService<Updates.UpdatesVersionSectionViewModel>) { Order = 50 });
        services.AddSingleton<Updates.UpdatesStatusSectionViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Updates, "Updates_StatusHeading", provider.GetRequiredService<Updates.UpdatesStatusSectionViewModel>) { Order = 300, IsOptional = true });

        // Status bar (E13-S04). Features add segments through IStatusBarContributor.
        services.AddSingleton<StatusBarViewModel>();

        // Unified search (E09-S01): the box in the toolbar and the notice above the results.
        services.TryAddSingleton<IReferenceImagePicker, AvaloniaReferenceImagePicker>();
        // The popup under the box (MFC-1140). Stories add sections with
        // services.TryAddEnumerable(ServiceDescriptor.Singleton<ISearchPopupSection, MySection>()); see docs/search-popup.md.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISearchPopupSection, Search.History.RecentSearchesSection>());
        services.AddSingleton<Search.Suggestions.SuggestionDataCache>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISearchPopupSection, Search.Suggestions.FilterBySection>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISearchPopupSection, Search.Suggestions.OperatorValuesSection>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISearchPopupSection, Search.Suggestions.SavedSearchesSection>(provider => new Search.Suggestions.SavedSearchesSection(
            provider.GetRequiredService<ISender>(),
            provider.GetRequiredService<SavedSearchManager>(),
            provider.GetRequiredService<Localizer>(),
            provider.GetRequiredService<ILibrarySession>(),
            provider.GetRequiredService<BrowserNavigator>(),
            logger: provider.GetService<ILogger<Search.Suggestions.SavedSearchesSection>>())));
        services.AddSingleton<SearchPopupViewModel>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISearchPopupSection, SearchSyntaxSection>());

        // The operators in the search text and the filters follow each other (E09-S10-T03).
        services.AddSingleton<SearchQuerySync>();
        services.AddSetting(SearchQuerySync.ShowFiltersAsOperators);

        // The Search settings page (E09-S08-T03): remembering recent searches and clearing them.
        services.AddSingleton<SearchSettingsSectionViewModel>();
        services.AddSingleton(provider => new CustomSettingsSection(
            SettingCategories.Search, "Settings_Search_Heading", provider.GetRequiredService<SearchSettingsSectionViewModel>) { Order = 100 });
        services.AddSingleton(provider => new SearchBarViewModel(
            provider.GetRequiredService<SearchResultSource>(),
            provider.GetRequiredService<ISender>(),
            provider.GetRequiredService<IReferenceImagePicker>(),
            provider.GetRequiredService<Localizer>(),
            thumbnails: provider.GetService<IThumbnailCache>() is null ? null : provider.GetRequiredService<ThumbnailLoader>(),
            analyzeNow: provider.GetService<ILibrarySession>() is null ? null : provider.GetRequiredService<AnalyzeNow>(),
            longVideos: provider.GetService<LongVideoQuestion>(),
            scope: provider.GetRequiredService<CollectionHeaderViewModel>(),
            clock: provider.GetRequiredService<TimeProvider>(),
            suggestions: provider.GetRequiredService<SearchPopupViewModel>(),
            sync: provider.GetRequiredService<SearchQuerySync>())
        {
            SaveButton = provider.GetService<ILibrarySession>() is null ? null : provider.GetRequiredService<SaveSearchButtonViewModel>(),
        });

        // Saved searches (E09-S09): the star in the search box, its dialogs and the Undo of an update.
        services.TryAddSingleton<ISavedSearchDialogs, SavedSearchDialogs>();
        services.AddSingleton(provider => new SavedSearchManager(
            provider.GetRequiredService<ISender>(),
            provider.GetRequiredService<ISavedSearchDialogs>(),
            provider.GetRequiredService<Localizer>(),
            provider.GetRequiredService<INotificationService>(),
            provider.GetService<ILibrarySession>())
        {
            ShowSearch = search => provider.GetRequiredService<SearchBarViewModel>().ShowSearch(search),
        });
        services.AddSingleton(provider => new SaveSearchButtonViewModel(
            provider.GetRequiredService<SearchResultSource>(),
            provider.GetRequiredService<SavedSearchManager>(),
            provider.GetRequiredService<Localizer>(),
            provider.GetRequiredService<Func<FilterBarViewModel>>(),
            provider.GetRequiredService<SortBarViewModel>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, SavedSearchCommands>());
        services.AddSingleton<SearchNoticeViewModel>();
        services.AddSingleton<FilterBarViewModel>();
        services.AddSingleton<Func<FilterBarViewModel>>(provider => provider.GetRequiredService<FilterBarViewModel>);
        services.AddSingleton<SortBarViewModel>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IToolbarContributor, SearchToolbar>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, FindSimilarCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, SearchCommands>());

        // Toolbar (E13-S03). Features fill its slots and add actions through IToolbarContributor.
        services.AddSingleton<ToolbarViewModel>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IToolbarContributor, BrowserToolbar>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IToolbarContributor, LibraryToolbar>());

        // Processing indicator (E05-S02).
        services.AddSingleton<ProgressFeed>();
        services.AddSingleton<ProcessingPause>();
        services.AddSingleton<ProcessingStatusSegment>();
        services.AddSingleton<ProcessingPanelViewModel>();
        services.AddSingleton<ProcessingPanelPresenter>();

        // Duplicates view (E12-S03).
        services.AddSingleton<KeeperRuleSettings>();
        services.AddSingleton<DuplicateComparisonViewModel>();
        services.AddSingleton<DuplicatesViewModel>();
        services.AddSingleton(provider => new Lazy<DuplicatesViewModel>(provider.GetRequiredService<DuplicatesViewModel>));
        services.AddSingleton<ICommandContributor>(provider => new Duplicates.DuplicateCommands(provider.GetRequiredService<Lazy<DuplicatesViewModel>>()));

        // Tags page (E07-S05).
        services.TryAddSingleton<ITagItemsNavigator>(provider => new TagItemsNavigator(provider));
        services.TryAddSingleton<ITagDialogs, TagDialogs>();
        services.AddSingleton<TagOperationMonitor>();
        services.AddSingleton<TagsViewModel>();
        services.AddSingleton(provider => new Lazy<TagsViewModel>(provider.GetRequiredService<TagsViewModel>));

        // Dashboard (E15-S05). Features add tiles, rows and parts through IDashboardContributor.
        services.AddSingleton(provider => new Dashboard.DashboardSearchWatcher(provider));
        services.AddSingleton(provider => new Dashboard.DashboardLink(provider.GetRequiredService<BrowserNavigator>(), provider));
        services.AddSingleton<ViewModels.Dashboard.DashboardViewModel>();
        services.AddSingleton(provider => new Lazy<ViewModels.Dashboard.DashboardViewModel>(provider.GetRequiredService<ViewModels.Dashboard.DashboardViewModel>));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Dashboard.IDashboardContributor, Dashboard.LibraryDashboard>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Dashboard.IDashboardContributor, Dashboard.ProcessingDashboard>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Dashboard.IDashboardContributor, Dashboard.ReviewDashboard>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Dashboard.IDashboardContributor, Dashboard.DateChartDashboard>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Dashboard.IDashboardContributor, Dashboard.ActivityDashboard>());
        services.TryAddSingleton<IDuplicateResolutionDialogs, DuplicateResolutionDialogs>();
        services.TryAddSingleton<IReviewGridDialog, ReviewGridDialog>();
        // The grid needs the thumbnail cache; a host without one (some headless tests) has no grid and Review shows only Single review.
        services.AddSingleton(provider => provider.GetService<IThumbnailCache>() is null ? null! : ActivatorUtilities.CreateInstance<ReviewGridViewModel>(provider));
        services.AddSingleton<ReviewPageViewModel>();
        services.AddSingleton<SingleReviewViewModel>();
        services.AddSingleton(provider => new Lazy<SingleReviewViewModel>(provider.GetRequiredService<SingleReviewViewModel>));
        services.AddSingleton<ICommandContributor>(provider => new SingleReviewCommands(provider.GetRequiredService<Lazy<SingleReviewViewModel>>(), provider.GetService<ReviewGridViewModel>()));
        services.AddSingleton(provider => new Lazy<BrowserPages>(provider.GetRequiredService<BrowserPages>));
        services.AddSingleton(provider => new Lazy<ViewModels.Import.ImportReportViewModel>(provider.GetRequiredService<ViewModels.Import.ImportReportViewModel>));
        services.AddSingleton<ICommandContributor>(provider => new Import.ReportCommands(provider.GetRequiredService<Lazy<ViewModels.Import.ImportReportViewModel>>()));
        services.AddSingleton<BrowserPages>();
        services.AddSingleton(provider => new BrowserNavigator(provider));
        services.AddSingleton<Func<NavigationPanelViewModel>>(provider => provider.GetRequiredService<NavigationPanelViewModel>);

        // Re-analysis comparison (E08-S06): a new page each time, which the host disposes when it closes.
        services.AddSingleton<Func<RunComparisonViewModel>>(provider => () => new RunComparisonViewModel(
            provider.GetRequiredService<ISender>(),
            provider.GetRequiredService<Localizer>(),
            provider.GetService<IThumbnailCache>() is null ? null : provider.GetRequiredService<ThumbnailLoader>(),
            provider.GetService<ILogger<RunComparisonViewModel>>(),
            provider.GetService<UnsavedChangesGuard>(),
            provider.GetService<IAnalysisDialogs>(),
            provider.GetService<INotificationService>()));
        services.AddSingleton<IRunComparisonHost>(provider => provider.GetRequiredService<BrowserPages>());

        // Activity log (E15-S04).
        services.AddSingleton<IActivityNavigator, ActivityNavigator>();
        services.AddSingleton<ActivityLogViewModel>();
        services.AddSingleton<ActivityLogPresenter>();

        // The in-app guide (E13-S13): a window of its own, made when it is first opened.
        services.TryAddSingleton<Guide.IGuideTextSource, Guide.ResourceGuideTextSource>();
        services.TryAddSingleton<Guide.IGuidePictures, Guide.GuidePictures>();
        services.TryAddSingleton<Guide.IGuideHost, Guide.GuideHost>();
        services.AddSingleton<Guide.GuideTexts>();
        services.AddSingleton<ViewModels.Guide.GuideViewModel>();
        services.AddSingleton<Guide.GuidePresenter>();
        services.TryAddSingleton(provider => new Lazy<Guide.GuidePresenter>(provider.GetRequiredService<Guide.GuidePresenter>));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, ActivityCommands>());

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, ProcessingCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, NavigationCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, CollectionCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, CollectionItemCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, ProcessingStatusSegment>(provider => provider.GetRequiredService<ProcessingStatusSegment>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, SelectionStatusSegment>());

        // Library statistics (E02-S05).
        services.AddSingleton<LibraryStatisticsMonitor>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, LibrarySummaryStatusSegment>());

        // The pause button (E05-S05) shares order -1 with the summary, so it's registered after it to sit on its left.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, ProcessingPauseSegment>());
        services.AddSingleton<LibraryInfoViewModel>();
        services.AddSingleton<LibraryInfoPresenter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, LibraryInfoCommands>());

        // M1 segments (E13-S04-T02).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, ResultCountStatusSegment>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, OfflineFoldersStatusSegment>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, MonitoringPauseSegment>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, ProviderStatusSegment>());

        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<MainWindow>();
        return services;
    }

    // The full-screen viewer (E14-S08). Its player is its own, as large as the screen up to 1080p; the details panel
    // lets its player go while the viewer is open.
    private static void AddViewer(IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, Viewer.ViewerCommands>());
        services.TryAddSingleton<Func<ViewModels.Viewer.ViewerViewModel>>(
            provider => () => provider.GetRequiredService<ViewModels.Viewer.ViewerViewModel>());
        services.TryAddSingleton<Func<IItemOpener>>(provider => () => provider.GetRequiredService<IItemOpener>());
        services.AddSingleton(provider =>
        {
            ViewModels.Viewer.ViewerViewModel? viewer = null;
            var video = provider.GetService<IMediaPreviewPlayerFactory>() is null ? null : new VideoPlayerViewModel(
                provider.GetService<IMediaPreviewPlayerFactory>(),
                provider.GetService<ISender>(),
                provider.GetService<ICapabilityGate>(),
                layout: null,
                provider.GetRequiredService<Localizer>(),
                provider.GetService<ILogger<VideoPlayerViewModel>>(),
                provider.GetRequiredService<TimeProvider>())
            {
                FrameLimit = () => ViewModels.Viewer.ViewerViewModel.VideoLimit(viewer!.ScreenPixels),
            };
            return viewer = new ViewModels.Viewer.ViewerViewModel(
                provider.GetRequiredService<ISender>(),
                provider.GetRequiredService<PreviewLoader>(),
                provider.GetRequiredService<ShellRegions>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetRequiredService<DetailsPanelViewModel>(),
                () => provider.GetRequiredService<Func<ThumbnailGridViewModel>>()().RequestFocus(),
                provider.GetRequiredService<Localizer>(),
                video,
                provider.GetRequiredService<TimeProvider>(),
                provider.GetService<UnsavedChangesGuard>(),
                provider.GetService<IMediaResultSource>() as IResultAnnotations,
                provider.GetService<IEjectNotifications>(),
                provider.GetService<ILogger<ViewModels.Viewer.ViewerViewModel>>(),
                provider.GetRequiredService<SelectionModel>(),
                provider.GetService<IMediaResultSource>() is null ? null : provider.GetRequiredService<IMediaResultSource>,
                (id, keepSelection) => provider.GetRequiredService<Func<ThumbnailGridViewModel>>()().RevealAsync(id, keepSelection),
                provider.GetService<IPlatformServices>(),
                provider.GetService<IAnimationSettings>(),
                provider.GetService<Playback.VideoPlayerLauncher>());
        });
    }

    private static void AddBackups(IServiceCollection services)
    {
        // Back up and restore (E02-S09).
        services.TryAddSingleton<Backups.LibraryBackupSettings>();
        services.TryAddSingleton<Backups.LibraryBackupRunner>();
        services.TryAddSingleton<Backups.LibraryBackupScheduler>();
        services.TryAddSingleton<Backups.RestoreActivity>();
        services.AddTransient<ViewModels.Backups.BackUpLibraryViewModel>();
        services.AddTransient<ViewModels.Backups.RestoreLibraryViewModel>();
        services.AddTransient<Func<ViewModels.Backups.RestoreLibraryViewModel>>(provider => provider.GetRequiredService<ViewModels.Backups.RestoreLibraryViewModel>);
        services.AddTransient<ViewModels.Backups.RestoreAsNewLibraryViewModel>();
        services.AddTransient<Func<ViewModels.Backups.RestoreAsNewLibraryViewModel>>(provider => provider.GetRequiredService<ViewModels.Backups.RestoreAsNewLibraryViewModel>);
        services.TryAddSingleton<Backups.IBackupDialogs>(provider => new Backups.RestoreChoiceDialogs(new Backups.BackupDialogs(
            provider.GetRequiredService<ViewModels.Backups.BackUpLibraryViewModel>,
            provider.GetRequiredService<ViewModels.Backups.RestoreLibraryViewModel>,
            provider.GetRequiredService<ViewModels.Backups.RestoreAsNewLibraryViewModel>,
            provider.GetRequiredService<Localization.Localizer>()), provider.GetRequiredService<UseCases.Libraries.ScheduledBackups.RestoreChoice>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandContributor, Backups.BackupCommands>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStatusBarContributor, Backups.BackupStatusSegment>());
    }
}
