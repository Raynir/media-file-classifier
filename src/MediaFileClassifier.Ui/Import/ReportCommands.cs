using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Import;

/// <summary>
/// The letter keys of the import report's Needs review list (D1501), as commands so they are in the keymap and the
/// shortcut reference. They decide the row that has the focus, also from one of its buttons.
/// </summary>
/// <param name="report">The report view model, created on first use.</param>
public sealed class ReportCommands(Lazy<ImportReportViewModel> report) : ICommandContributor
{
    /// <summary>The Merge command ID (M).</summary>
    public const string Merge = "report.merge";

    /// <summary>The Skip command ID (S).</summary>
    public const string Skip = "report.skip";

    // The row only once the report exists; asking never creates it.
    private ReviewRowViewModel? Row => report.IsValueCreated ? report.Value.Review.FocusedRow?.Invoke() : null;

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        Add(registry, Merge, 40, "Review_Merge", row => row.IsMerge = true);
        Add(registry, Skip, 41, "Review_Skip", row => row.IsSkip = true);
    }

    private void Add(CommandRegistry registry, string id, int order, string labelKey, Action<ReviewRowViewModel> decide)
        => registry.Add(new AppCommand(id, CommandGroups.ShortcutOnly, order, labelKey, () =>
        {
            if (Row is { } row)
            {
                decide(row);
            }
        })
        {
            InContextMenu = false,
            AppliesTo = () => Row is not null,
        });
}
