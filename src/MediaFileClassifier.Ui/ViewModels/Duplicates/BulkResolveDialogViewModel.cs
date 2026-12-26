using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Duplicates.Resolution.BulkResolution;

namespace MediaFileClassifier.Ui.ViewModels.Duplicates;

/// <summary>
/// The "Resolve all exact groups" dialog (E12-S04-T05): the totals, the options of the resolve dialog without conflict
/// choices (the keeper's value wins, D594), and every file path in a virtualised list. With the trash option the warning
/// shows and the button names how many files go to the trash.
/// </summary>
public sealed partial class BulkResolveDialogViewModel : ViewModelBase
{
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="BulkResolveDialogViewModel"/> class.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="hasPairedRaw">Whether a file to remove has a paired RAW file, which stays.</param>
    public BulkResolveDialogViewModel(BulkResolutionPlan plan, Localizer localizer, bool hasPairedRaw = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(localizer);

        Plan = plan;
        HasPairedRaw = hasPairedRaw;
        this.localizer = localizer;
        Paths = [.. plan.Paths];
        SummaryText = localizer.Format("Duplicates_Bulk_Summary", Format.Number(plan.Groups.Count), Format.Number(Paths.Count), Format.FileSize(plan.WastedBytes));
        SkippedText = plan.SkippedGroups > 0 ? localizer.Format("Duplicates_Bulk_Skipped", Format.Number(plan.SkippedGroups)) : string.Empty;
        PathsHeader = localizer.Format("Duplicates_Bulk_ShowPaths", Format.Number(Paths.Count));
        TrashWarning = localizer.Format("Duplicates_Resolve_TrashWarning", Format.Number(Paths.Count));
        ResolveText = localizer.Get("Duplicates_Bulk_Button");
    }

    /// <summary>
    /// Raised when the user resolves (<see langword="true"/>) or cancels (<see langword="false"/>).
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>Gets the plan.</summary>
    public BulkResolutionPlan Plan { get; }

    /// <summary>Gets the totals, e.g. "128 groups · 211 files to remove · 9.3 GB wasted".</summary>
    public string SummaryText { get; }

    /// <summary>Gets how many groups are left out because no member can be kept, or an empty text.</summary>
    public string SkippedText { get; }

    /// <summary>Gets a value indicating whether groups are left out.</summary>
    public bool HasSkipped => SkippedText.Length > 0;

    /// <summary>Gets a value indicating whether the dialog says that paired RAW files stay (MFC-675).</summary>
    public bool HasPairedRaw { get; }

    /// <summary>Gets every file to remove.</summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>Gets the header of the path list.</summary>
    public string PathsHeader { get; }

    /// <summary>Gets the trash warning.</summary>
    public string TrashWarning { get; }

    /// <summary>Gets or sets a value indicating whether the others' metadata is merged into the keepers.</summary>
    [ObservableProperty]
    public partial bool MergeMetadata { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the others are removed from the library.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveToTrash), nameof(ShowsPairedRawNote))]
    public partial bool RemoveFromLibrary { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the others' files are moved to the trash.</summary>
    [ObservableProperty]
    public partial bool MoveToTrash { get; set; }

    /// <summary>Gets a value indicating whether the trash option can be ticked: only with removal (D024).</summary>
    public bool CanMoveToTrash => RemoveFromLibrary;

    /// <summary>
    /// Gets a value indicating whether the dialog says that paired RAW files stay: only when their photo is removed.
    /// </summary>
    public bool ShowsPairedRawNote => HasPairedRaw && RemoveFromLibrary;

    /// <summary>Gets or sets a value indicating whether the path list is open; ticking the trash opens it.</summary>
    [ObservableProperty]
    public partial bool IsPathListOpen { get; set; }

    /// <summary>Gets the text of the resolve button.</summary>
    [ObservableProperty]
    public partial string ResolveText { get; private set; }

    /// <summary>Gets what the user chose.</summary>
    public DuplicateResolutionOptions Options => new(MergeMetadata, RemoveFromLibrary, MoveToTrash && RemoveFromLibrary);

    partial void OnRemoveFromLibraryChanged(bool value)
    {
        if (!value)
        {
            MoveToTrash = false;
        }
    }

    partial void OnMoveToTrashChanged(bool value)
    {
        if (value)
        {
            IsPathListOpen = true;
        }

        ResolveText = value
            ? localizer.Format("Duplicates_Bulk_ButtonTrash", Format.Number(Paths.Count))
            : localizer.Get("Duplicates_Bulk_Button");
    }

    [RelayCommand]
    private void Resolve() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}
