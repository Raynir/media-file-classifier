using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Ui.Export;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Rescan;
using MediaFileClassifier.Ui.ViewModels.Export;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.Subfolders;
using MediaFileClassifier.UseCases.Libraries;
using MediaFileClassifier.UseCases.Libraries.GetIndexedFolders;
using MediatR;

namespace MediaFileClassifier.Ui.Navigation;

/// <summary>
/// The Folders section (E13-S02-T03): the indexed folders with their item counts and Online/Offline state, and their
/// subfolders as browsable scopes, taken from the items' paths. The header opens the folders dialog, and folders
/// dropped on the section are added through it (E02-S03).
/// </summary>
public sealed class FolderNavigation : INavigationContributor
{
    /// <summary>The section key.</summary>
    public const string SectionKey = "folders";

    private readonly ISender sender;
    private readonly LibraryDialogs dialogs;
    private readonly Localizer localizer;
    private readonly RescanRunner? rescan;
    private readonly AnalysisRunner? analysis;
    private readonly IPlatformServices? platform;
    private readonly IExportMetadataDialog? exportDialog;

    // As last read. A refresh keeps the shown entries and their actions, so the actions look the folder up when they run:
    // its path changes, for one, when another drive takes over.
    private readonly Dictionary<Id<IndexedFolder>, IndexedFolder> latest = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="FolderNavigation"/> class.
    /// </summary>
    /// <param name="sender">Sends the folder queries.</param>
    /// <param name="dialogs">Opens the folders dialog.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="rescan">Rescans a folder, or <see langword="null"/> to leave Rescan out.</param>
    /// <param name="analysis">Analyzes a folder, or <see langword="null"/> to leave Analyze out.</param>
    /// <param name="platform">Reveals a folder, or <see langword="null"/> to leave that out.</param>
    /// <param name="exportDialog">Exports a folder, or <see langword="null"/> to leave that out.</param>
    public FolderNavigation(
        ISender sender,
        LibraryDialogs dialogs,
        Localizer localizer,
        RescanRunner? rescan = null,
        AnalysisRunner? analysis = null,
        IPlatformServices? platform = null,
        IExportMetadataDialog? exportDialog = null)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.dialogs = dialogs;
        this.localizer = localizer;
        this.rescan = rescan;
        this.analysis = analysis;
        this.platform = platform;
        this.exportDialog = exportDialog;
        Section = new NavigationSection(SectionKey, localizer.Get("Navigation_Folders"), order: 100)
        {
            Action = new AsyncRelayCommand(() => dialogs.ShowIndexedFoldersAsync()),
            ActionLabel = localizer.Get("Command_ManageFolders").Replace("_", string.Empty, StringComparison.Ordinal),
            ActionIconKey = "Icon.Settings",
            DropFolders = dialogs.ShowIndexedFoldersAsync,
        };
    }

    /// <inheritdoc />
    public NavigationSection Section { get; }

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var folders = await sender.Send(new GetIndexedFoldersQuery(), cancellationToken);
        NavigationEntry.Merge(Section.Entries, [.. folders.Select(ToEntry)]);
        foreach (var entry in Section.Entries.Where(entry => entry.IsExpanded).ToList())
        {
            await entry.RefreshChildrenAsync(cancellationToken);
        }
    }

    private static string NameOf(string path) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    private NavigationEntry ToEntry(IndexedFolderSummary summary)
    {
        var folder = summary.Folder;
        latest[folder.Id] = folder;
        return new NavigationEntry(folder.Id.ToString(), NameOf(folder.DisplayPath), "Icon.FolderOpen", new FolderScope(folder.Id), token => LoadSubfoldersAsync(folder, string.Empty, token))
        {
            Actions = FolderActions(folder),
            Description = folder.DisplayPath,
            Count = summary.ItemCount,
            IsOffline = summary.State == IndexedFolderState.Offline,
            OfflineText = localizer.Get("Folders_State_Offline"),
        };
    }

    // The same commands as the buttons of the Manage folders dialog, for one folder (MFC-1259).
    private List<NavigationAction> FolderActions(IndexedFolder folder)
    {
        var actions = new List<NavigationAction>();
        if (rescan is not null)
        {
            actions.Add(new NavigationAction(Label("Folders_Rescan"), new AsyncRelayCommand(() => RescanAsync(folder.Id))));
        }

        if (analysis is not null)
        {
            actions.Add(new NavigationAction(Label("Folders_Analyze"), new AsyncRelayCommand(() => analysis.StartAsync(AnalysisScope.Folder(folder.Id)))));
        }

        actions.AddRange(RevealAction(folder.Id, string.Empty));
        if (exportDialog is not null)
        {
            actions.Add(new NavigationAction(
                localizer.Get("Command_ExportFolder"),
                new AsyncRelayCommand(() => exportDialog.ShowAsync(new ExportPreset(PackageScope.Folders, [folder.Id])))));
        }

        actions.Add(new NavigationAction(Label("Command_ManageFolders"), new AsyncRelayCommand(() => dialogs.ShowIndexedFoldersAsync()), StartsGroup: actions.Count > 0));
        return actions;
    }

    private IEnumerable<NavigationAction> RevealAction(Id<IndexedFolder> folderId, string subfolder)
    {
        if (platform is { CanRevealInFileExplorer: true } services)
        {
            yield return new NavigationAction(
                Label("Command_RevealInExplorer"),
                new AsyncRelayCommand(() => services.RevealInFileExplorerAsync(new FileLocation(latest[folderId].ToHandle(), subfolder))));
        }
    }

    private async Task RescanAsync(Id<IndexedFolder> folderId)
    {
        if ((await rescan!.StartAsync(folderId)).Message is { } message)
        {
            await rescan.ShowMessageAsync(message);
        }
    }

    // A menu label without the access key's underscore.
    private string Label(string key) => localizer.Get(key).Replace("_", string.Empty, StringComparison.Ordinal);

    private async Task<IReadOnlyList<NavigationEntry>> LoadSubfoldersAsync(IndexedFolder folder, string subfolder, CancellationToken cancellationToken)
    {
        var folderId = folder.Id;
        var subfolders = await sender.Send(new GetSubfoldersQuery(folderId, subfolder), cancellationToken);
        return
        [
            .. subfolders.Select(child => new NavigationEntry(
                child.Name,
                child.Name,
                "Icon.FolderOpen",
                new FolderScope(folderId, child.Path),
                token => LoadSubfoldersAsync(folder, child.Path, token))
            {
                Actions = [.. RevealAction(folderId, child.Path)],
                Count = child.ItemCount,
            }),
        ];
    }
}
