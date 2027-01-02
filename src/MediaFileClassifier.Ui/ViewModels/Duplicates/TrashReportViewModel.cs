using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Duplicates;

/// <summary>
/// The report after a resolution that asked for the trash (E12-S04-T04, D593): every file handed to the trash with what
/// happened to it. It is shown only when a file was skipped or failed.
/// </summary>
public sealed partial class TrashReportViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TrashReportViewModel"/> class.
    /// </summary>
    /// <param name="members">The members of the resolution; the keeper and members not handed to the trash are left out.</param>
    /// <param name="localizer">UI strings.</param>
    public TrashReportViewModel(IEnumerable<DuplicateResolutionMember> members, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(localizer);

        Files =
        [
            .. members
                .Where(member => member.Action is DuplicateMemberAction.Trashed or DuplicateMemberAction.TrashSkipped or DuplicateMemberAction.TrashFailed)
                .OrderBy(member => member.Action == DuplicateMemberAction.Trashed)
                .Select(member => new TrashReportLine(member.Path, Describe(member, localizer), member.Action != DuplicateMemberAction.Trashed)),
        ];
        Intro = localizer.Plural("Duplicates_Report_Intro", Files.Count, Format.Number(Files.Count(file => file.IsProblem)), Format.Number(Files.Count));
    }

    /// <summary>
    /// Raised when the user closes the report.
    /// </summary>
    public event EventHandler? Closed;

    /// <summary>
    /// Gets the summary: how many files stayed where they are.
    /// </summary>
    public string Intro { get; }

    /// <summary>
    /// Gets every file handed to the trash, the ones that stayed first.
    /// </summary>
    public IReadOnlyList<TrashReportLine> Files { get; }

    /// <summary>
    /// Gets a value indicating whether a file was skipped or failed, i.e. whether the report must be shown.
    /// </summary>
    public bool HasProblems => Files.Any(file => file.IsProblem);

    private static string Describe(DuplicateResolutionMember member, Localizer localizer) => member.Action switch
    {
        DuplicateMemberAction.Trashed => localizer.Get("Duplicates_Report_Trashed"),
        DuplicateMemberAction.TrashFailed => localizer.Format("Duplicates_Report_Failed", member.Reason ?? string.Empty),
        _ => localizer.Get("Duplicates_Report_Reason_" + (member.Reason is "ReadOnly" or "NotFound" or "NotAFile" or "Cancelled" ? member.Reason : "NoTrash")),
    };

    [RelayCommand]
    private void Close() => Closed?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// One file in the trash report.
/// </summary>
/// <param name="Path">The file's path.</param>
/// <param name="Outcome">What happened to it.</param>
/// <param name="IsProblem">Whether it stayed where it is.</param>
public sealed record TrashReportLine(string Path, string Outcome, bool IsProblem);
