using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionPreview;

namespace MediaFileClassifier.Ui.ViewModels.Duplicates;

/// <summary>
/// What the user chose in the resolve dialog.
/// </summary>
public enum ResolveGroupAnswer
{
    /// <summary>The dialog was closed without a choice.</summary>
    Cancel,

    /// <summary>Resolve the group with the dialog's keeper and options.</summary>
    Resolve,

    /// <summary>Mark the group as not duplicates.</summary>
    NotDuplicates,
}

/// <summary>
/// The resolve dialog of one duplicate group (E12-S04-T03, D592): the keeper, which can be changed, merge metadata (on)
/// with the conflicts to pick a value for, remove the others from the library (on), move their files to the system trash
/// (off, needs removal), and "Not duplicates". Ticking the trash option shows a warning with every path and turns the
/// primary button into a danger-styled "Resolve and move N files to trash" (E12-S04-T04, D593).
/// </summary>
public sealed partial class ResolveGroupDialogViewModel : ViewModelBase
{
    private static readonly Dictionary<DescriptiveField, string> FieldLabels = new()
    {
        [DescriptiveField.Title] = "Details_Title_Label",
        [DescriptiveField.Description] = "Details_Description",
        [DescriptiveField.Summary] = "Editor_Field_Summary",
        [DescriptiveField.Notes] = "Editor_Field_Notes",
        [DescriptiveField.Objects] = "Editor_Field_Objects",
        [DescriptiveField.Scenes] = "Editor_Field_Scenes",
        [DescriptiveField.Actions] = "Editor_Field_Actions",
        [DescriptiveField.Emotions] = "Editor_Field_Emotions",
        [DescriptiveField.OcrText] = "Editor_Field_OcrText",
        [DescriptiveField.Transcript] = "Editor_Field_Transcript",
    };

    private readonly Localizer localizer;
    private readonly Func<Id<MediaItem>, Task<DuplicateResolutionPreview?>> loadPreview;
    private bool loading;

    /// <summary>
    /// Initializes a new instance of the <see cref="ResolveGroupDialogViewModel"/> class.
    /// </summary>
    /// <param name="preview">What resolving with the current keeper would do.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="loadPreview">Loads the preview for another keeper.</param>
    public ResolveGroupDialogViewModel(
        DuplicateResolutionPreview preview,
        Localizer localizer,
        Func<Id<MediaItem>, Task<DuplicateResolutionPreview?>> loadPreview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(localizer);

        this.localizer = localizer;
        this.loadPreview = loadPreview;
        Preview = preview;
        KeeperText = string.Empty;
        OthersText = string.Empty;
        ConflictsHeader = string.Empty;
        TrashWarning = string.Empty;
        ResolveText = string.Empty;
        Apply(preview);
    }

    /// <summary>
    /// Raised when the user chose.
    /// </summary>
    public event EventHandler<ResolveGroupAnswer>? Answered;

    /// <summary>
    /// Gets the preview for the current keeper.
    /// </summary>
    [ObservableProperty]
    public partial DuplicateResolutionPreview Preview { get; private set; }

    /// <summary>
    /// Gets the keeper's file name, folder and size.
    /// </summary>
    [ObservableProperty]
    public partial string KeeperText { get; private set; }

    /// <summary>
    /// Gets the other members' file names.
    /// </summary>
    [ObservableProperty]
    public partial string OthersText { get; private set; }

    /// <summary>
    /// Gets the members that can become the keeper, shown after "Change…".
    /// </summary>
    public ObservableCollection<KeeperChoiceViewModel> KeeperChoices { get; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether the keeper choices are shown.
    /// </summary>
    [ObservableProperty]
    public partial bool IsChangingKeeper { get; set; }

    /// <summary>
    /// Gets a value indicating whether another member can be kept instead.
    /// </summary>
    public bool CanChangeKeeper => KeeperChoices.Count > 1;

    /// <summary>
    /// Gets or sets a value indicating whether the others' metadata is merged into the keeper.
    /// </summary>
    [ObservableProperty]
    public partial bool MergeMetadata { get; set; } = true;

    /// <summary>
    /// Gets the fields where the members' values differ, with the keeper's value pre-picked.
    /// </summary>
    public ObservableCollection<MergeConflictViewModel> Conflicts { get; } = [];

    /// <summary>
    /// Gets a value indicating whether there are conflicts.
    /// </summary>
    public bool HasConflicts => Conflicts.Count > 0;

    /// <summary>
    /// Gets the header of the conflict section, with their number.
    /// </summary>
    [ObservableProperty]
    public partial string ConflictsHeader { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether the others are removed from the library.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveToTrash), nameof(ShowsPairedRawNote))]
    public partial bool RemoveFromLibrary { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the others' files are moved to the system trash. It is off unless the
    /// user ticks it, and only possible while the others are removed from the library (D024).
    /// </summary>
    [ObservableProperty]
    public partial bool MoveToTrash { get; set; }

    /// <summary>
    /// Gets a value indicating whether the trash option can be ticked: only while the others are removed.
    /// </summary>
    public bool CanMoveToTrash => RemoveFromLibrary;

    /// <summary>
    /// Gets a value indicating whether the dialog says that paired RAW files stay: only when their photo is removed.
    /// </summary>
    public bool ShowsPairedRawNote => HasPairedRaw && RemoveFromLibrary;

    /// <summary>
    /// Gets the paths of the files that would go to the trash, every one of them.
    /// </summary>
    public ObservableCollection<string> TrashPaths { get; } = [];

    /// <summary>
    /// Gets the warning shown while the trash option is ticked.
    /// </summary>
    [ObservableProperty]
    public partial string TrashWarning { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a file to remove has a paired RAW file, which stays (MFC-675).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPairedRawNote))]
    public partial bool HasPairedRaw { get; private set; }

    /// <summary>
    /// Gets the primary button's text: "Resolve", or "Resolve and move N files to trash".
    /// </summary>
    [ObservableProperty]
    public partial string ResolveText { get; private set; }

    /// <summary>
    /// Gets the options the user chose. Trash is never asked without removal.
    /// </summary>
    public DuplicateResolutionOptions Options => new(MergeMetadata, RemoveFromLibrary, MoveToTrash && RemoveFromLibrary);

    /// <summary>
    /// Gets the value the user picked for each conflict where it isn't the keeper's.
    /// </summary>
    public IReadOnlyDictionary<DescriptiveField, FieldValue> Choices =>
        Conflicts
            .Select(conflict => (conflict.Field, Picked: conflict.Options.FirstOrDefault(option => option.IsSelected)))
            .Where(pair => pair.Picked is { IsKeeper: false })
            .ToDictionary(pair => pair.Field, pair => pair.Picked!.Value);

    /// <summary>
    /// Makes another member the keeper and loads what resolving with it would do.
    /// </summary>
    /// <param name="choice">The member.</param>
    /// <returns>A task.</returns>
    [RelayCommand]
    public async Task PickKeeperAsync(KeeperChoiceViewModel? choice)
    {
        if (choice is null || loading || choice.ItemId == Preview.KeeperId)
        {
            IsChangingKeeper = false;
            return;
        }

        loading = true;
        try
        {
            if (await loadPreview(choice.ItemId).ConfigureAwait(true) is { } preview)
            {
                Apply(preview);
            }
        }
        finally
        {
            loading = false;
            IsChangingKeeper = false;
        }
    }

    partial void OnRemoveFromLibraryChanged(bool value)
    {
        if (!value)
        {
            MoveToTrash = false;
        }
    }

    partial void OnMoveToTrashChanged(bool value) => UpdateResolveText();

    private void UpdateResolveText() =>
        ResolveText = MoveToTrash
            ? localizer.Format("Duplicates_Resolve_ButtonTrash", Format.Number(TrashPaths.Count))
            : localizer.Get("Duplicates_Resolve_Button");

    [RelayCommand]
    private void ToggleChangeKeeper() => IsChangingKeeper = !IsChangingKeeper;

    [RelayCommand]
    private void Resolve() => Answered?.Invoke(this, ResolveGroupAnswer.Resolve);

    [RelayCommand]
    private void NotDuplicates() => Answered?.Invoke(this, ResolveGroupAnswer.NotDuplicates);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, ResolveGroupAnswer.Cancel);

    private void Apply(DuplicateResolutionPreview preview)
    {
        Preview = preview;
        HasPairedRaw = preview.Others.Any(member => member.HasPairedRaw);
        var keeper = preview.Keeper;
        KeeperText = localizer.Format("Duplicates_Resolve_KeeperText", keeper.FileName, keeper.DisplayPath, Format.FileSize(keeper.SizeBytes));
        OthersText = localizer.Format(
            "Duplicates_Resolve_Others",
            Format.Number(preview.Others.Count),
            string.Join(" · ", preview.Others.Select(member => member.FileName)));

        KeeperChoices.Clear();
        foreach (var member in preview.Members.Where(member => member.IsAvailable))
        {
            KeeperChoices.Add(new KeeperChoiceViewModel(member.ItemId, $"{member.FileName} ({member.DisplayPath})", member.ItemId == preview.KeeperId));
        }

        var names = preview.Members.ToDictionary(member => member.ItemId, member => member.FileName);
        Conflicts.Clear();
        foreach (var conflict in preview.Conflicts)
        {
            List<MergeConflictOptionViewModel> options =
            [
                new(conflict.KeeperValue, localizer.Format("Duplicates_Resolve_KeeperValue", conflict.KeeperValue.Text), isKeeper: true) { IsSelected = true },
                .. conflict.Alternatives.Select(alternative => new MergeConflictOptionViewModel(
                    alternative.Value,
                    localizer.Format("Duplicates_Resolve_MemberValue", names.GetValueOrDefault(alternative.ItemId) ?? string.Empty, alternative.Value.Text),
                    isKeeper: false)),
            ];
            var label = FieldLabels.TryGetValue(conflict.Field, out var key) ? localizer.Get(key) : conflict.Field.ToString();
            Conflicts.Add(new MergeConflictViewModel(conflict.Field, label, options));
        }

        ConflictsHeader = localizer.Format("Duplicates_Resolve_Conflicts", Format.Number(Conflicts.Count));
        TrashPaths.Clear();
        foreach (var member in preview.Others)
        {
            TrashPaths.Add(member.FullPath ?? member.DisplayPath);
        }

        TrashWarning = localizer.Format("Duplicates_Resolve_TrashWarning", Format.Number(TrashPaths.Count));
        UpdateResolveText();
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(CanChangeKeeper));
    }
}

/// <summary>
/// A member that can become the keeper.
/// </summary>
/// <param name="ItemId">The member.</param>
/// <param name="Label">Its file name and path.</param>
/// <param name="IsKeeper">Whether it is the keeper now.</param>
public sealed record KeeperChoiceViewModel(Id<MediaItem> ItemId, string Label, bool IsKeeper);

/// <summary>
/// A field whose value differs between the keeper and other members.
/// </summary>
/// <param name="Field">The field.</param>
/// <param name="Label">The field's name.</param>
/// <param name="Options">The values to pick from, the keeper's first.</param>
public sealed record MergeConflictViewModel(DescriptiveField Field, string Label, IReadOnlyList<MergeConflictOptionViewModel> Options);

/// <summary>
/// One value of a conflicting field.
/// </summary>
public sealed partial class MergeConflictOptionViewModel : ObservableObject
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MergeConflictOptionViewModel"/> class.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="label">What the option shows: whose value it is, and the value.</param>
    /// <param name="isKeeper">Whether it is the keeper's value.</param>
    public MergeConflictOptionViewModel(FieldValue value, string label, bool isKeeper)
    {
        Value = value;
        Label = label;
        IsKeeper = isKeeper;
    }

    /// <summary>
    /// Gets the value.
    /// </summary>
    public FieldValue Value { get; }

    /// <summary>
    /// Gets what the option shows.
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// Gets a value indicating whether it is the keeper's value.
    /// </summary>
    public bool IsKeeper { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the option is picked.
    /// </summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
