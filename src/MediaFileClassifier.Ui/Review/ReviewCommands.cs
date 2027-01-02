using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Navigation;

namespace MediaFileClassifier.Ui.Review;

/// <summary>
/// The Review pending items command in the Library menu (E08-S01-T04): opens the Review page. It's disabled while
/// no library is open or nothing waits for review.
/// </summary>
/// <param name="panel">Gets the navigation panel; it is resolved when the command runs, so registering the command needs none of the pages.</param>
/// <param name="pending">The number of items waiting for review.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="session">Holds the open library.</param>
public sealed class ReviewCommands(Func<NavigationPanelViewModel> panel, PendingReviewCount pending, Localizer localizer, ILibrarySession session) : ICommandContributor
{
    /// <summary>Command ID: open the Review page.</summary>
    public const string ReviewPending = "library.review-pending";

    private void Open()
    {
        // Selecting the entry opens the page and marks the entry, like a click.
        var navigation = panel();
        var entry = navigation.Sections.SelectMany(section => section.Entries).FirstOrDefault(candidate => candidate.Key == LibraryNavigation.PendingReviewKey);
        navigation.Select(entry);
    }

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var command = registry.Add(new AppCommand(ReviewPending, CommandGroups.View, 120, "Command_ReviewPending", Open)
        {
            Submenu = Navigation.NavigationCommands.GoToSubmenu,
            WhyDisabled = () => session.Current is null
                ? localizer.Get("Command_NoLibraryOpen")
                : pending.Value == 0 ? localizer.Get("Command_ReviewPending_Nothing") : null,
        });
        pending.Changed += (_, _) => UiDispatch.Post(command.Refresh);
        session.CurrentChanged += (_, _) => UiDispatch.Post(command.Refresh);
    }
}
