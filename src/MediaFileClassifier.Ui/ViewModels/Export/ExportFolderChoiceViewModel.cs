using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.LibraryPackages.ExportOptions;

namespace MediaFileClassifier.Ui.ViewModels.Export;

/// <summary>
/// One folder in the export dialog's checklist (E07-S08 section 2.2).
/// </summary>
public sealed partial class ExportFolderChoiceViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ExportFolderChoiceViewModel"/> class.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="isChosen">Whether it starts ticked.</param>
    /// <param name="localizer">UI strings.</param>
    public ExportFolderChoiceViewModel(ExportFolderInfo folder, bool isChosen, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(localizer);

        Id = folder.Id;
        Label = folder.Label;
        ItemCount = folder.ItemCount;
        IsOffline = folder.IsOffline;
        IsChosen = isChosen;
        Count = ExportMetadataViewModel.Items(localizer, folder.ItemCount);
        OfflineLabel = localizer.Get("Export_Folders_Offline");
        AccessibleName = folder.IsOffline ? localizer.Format("Export_Folders_NameOffline", folder.Label, Count) : localizer.Format("Export_Folders_Name", folder.Label, Count);
    }

    /// <summary>
    /// Gets the folder.
    /// </summary>
    public Id<IndexedFolder> Id { get; }

    /// <summary>
    /// Gets the last segment of the folder's path.
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// Gets the folder's items that aren't excluded.
    /// </summary>
    public int ItemCount { get; }

    /// <summary>
    /// Gets whether the folder is offline.
    /// </summary>
    public bool IsOffline { get; }

    /// <summary>
    /// Gets the count, as text.
    /// </summary>
    public string Count { get; }

    /// <summary>
    /// Gets the word "Offline".
    /// </summary>
    public string OfflineLabel { get; }

    /// <summary>
    /// Gets the screen reader name.
    /// </summary>
    public string AccessibleName { get; }

    /// <summary>
    /// Gets or sets whether the folder is exported.
    /// </summary>
    [ObservableProperty]
    public partial bool IsChosen { get; set; }
}
