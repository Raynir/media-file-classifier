using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Review;

/// <summary>
/// The Review pending items command in the Library menu (E08-S01-T04): opens the Review page. It's disabled while
/// no library is open or nothing waits for review.
/// </summary>
/// <param name="pages">Gets the object that opens the Review page; it is resolved when the command runs, so registering the command needs none of the pages.</param>
/// <param name="pending">The number of items waiting for review.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="session">Holds the open library.</param>
public sealed class ReviewCommands(Func<BrowserPages> pages, PendingReviewCount pending, Localizer localizer, ILibrarySession session) : ICommandContributor
{
    /// <summary>Command ID: open the Review page.</summary>
    public const string ReviewPending = "library.review-pending";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var command = registry.Add(new AppCommand(ReviewPending, CommandGroups.Library, 130, "Command_ReviewPending", () => pages().ShowReview())
        {
            WhyDisabled = () => session.Current is null
                ? localizer.Get("Command_NoLibraryOpen")
                : pending.Value == 0 ? localizer.Get("Command_ReviewPending_Nothing") : null,
        });
        pending.Changed += (_, _) => Dispatcher.UIThread.Post(command.Refresh);
        session.CurrentChanged += (_, _) => Dispatcher.UIThread.Post(command.Refresh);
    }
}
