namespace MediaFileClassifier.UseCases.Common.Notifications;

/// <summary>
/// How important a notification is (E15-S01). Errors and warnings always show and stay until dismissed;
/// informational ones can be turned off in the settings and disappear by themselves (D435).
/// </summary>
public enum NotificationSeverity
{
    /// <summary>Neutral information, e.g. a background task's status.</summary>
    Info,

    /// <summary>Something finished well.</summary>
    Success,

    /// <summary>Something finished, but not everything worked, or needs a look.</summary>
    Warning,

    /// <summary>Something went wrong and needs attention.</summary>
    Error,
}

/// <summary>
/// The button of a notification: it runs an application command, e.g. opens a view, or its own action when
/// that depends on what the notification is about.
/// </summary>
/// <param name="Label">The button's text, already localized.</param>
/// <param name="CommandId">The ID of the application command to run.</param>
public sealed record NotificationAction(string Label, string CommandId)
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationAction"/> class for an action of its own.
    /// </summary>
    /// <param name="label">The button's text, already localized.</param>
    /// <param name="run">What the button does.</param>
    public NotificationAction(string label, Func<Task> run)
        : this(label, string.Empty)
    {
        Run = run;
    }

    /// <summary>
    /// Gets the action run instead of a command, or <see langword="null"/> to run <see cref="CommandId"/>.
    /// </summary>
    public Func<Task>? Run { get; }

    /// <summary>
    /// Gets a value indicating whether the button still works after a restart, so the history saves it (D1348). Set it
    /// only for a command that opens the current state, whatever ran before.
    /// </summary>
    public bool IsLasting { get; init; }

    /// <summary>
    /// Gets the file the button shows in the file manager instead of running anything, or <see langword="null"/>.
    /// </summary>
    public string? FilePath { get; init; }

    /// <summary>
    /// Gets a value indicating whether the history saves the button. An action of its own can't be saved.
    /// </summary>
    public bool CanBeSaved => IsLasting && Run is null && (FilePath is not null || CommandId.Length > 0);

    /// <summary>
    /// Makes a lasting button that shows a file in the file manager.
    /// </summary>
    /// <param name="label">The button's text, already localized.</param>
    /// <param name="path">The file.</param>
    /// <returns>The button.</returns>
    public static NotificationAction ShowFile(string label, string path) => new(label, string.Empty) { FilePath = path, IsLasting = true };
}

/// <summary>
/// One message for the user, shown as a toast (E15-S01).
/// </summary>
/// <param name="Message">The text, already localized. One summary per job, never one per item.</param>
/// <param name="Severity">How important it is.</param>
/// <param name="Action">What the user can do about it, or <see langword="null"/>.</param>
/// <param name="Key">Identifies what the notification is about, e.g. <c>provider.lm-studio</c>. A new notification
/// replaces an earlier one with the same key, so a repeated condition shows once. <see langword="null"/> for none.</param>
/// <param name="AlwaysShow">Shows an informational notification even while the user turned those off, for the
/// direct answer to a click that has no other visible result, such as Help › Copy diagnostics (E19-S08-T03).</param>
/// <param name="Sticky">Keeps an informational notification until the user closes it, like warnings, for news that must
/// not vanish unseen, such as an available update (E19-S05, D837).</param>
public sealed record Notification(
    string Message,
    NotificationSeverity Severity = NotificationSeverity.Info,
    NotificationAction? Action = null,
    string? Key = null,
    bool AlwaysShow = false,
    bool Sticky = false)
{
    /// <summary>
    /// Gets a value indicating whether the notification can be turned off in the settings. Errors and warnings never can.
    /// </summary>
    public bool IsInformational => Severity is NotificationSeverity.Info or NotificationSeverity.Success;

    /// <summary>
    /// Gets a text that replaces <see cref="Message"/> while the toast shows and can change, such as a countdown
    /// (E19-S05-T02), or <see langword="null"/>.
    /// </summary>
    public NotificationText? LiveMessage { get; init; }

    /// <summary>
    /// Gets what to do when the user closes the toast without its action (× or Esc), or <see langword="null"/>.
    /// </summary>
    public Action? Closed { get; init; }

    /// <summary>
    /// Gets whether the history keeps the notification (D1345), or <see langword="null"/> for the default: warnings and
    /// errors only. Set it for the end of background work and for update news.
    /// </summary>
    public bool? Kept { get; init; }

    /// <summary>
    /// Gets a value indicating whether the history keeps the notification.
    /// </summary>
    public bool IsKept => Kept ?? !IsInformational;

    /// <summary>
    /// Gets a value indicating whether the user has seen the result already, in the dialog that shows it. A kept one goes
    /// into the history as read, and no toast shows. While the app isn't in front, the notification service doesn't count it as seen.
    /// </summary>
    public bool IsSeen { get; init; }

    /// <summary>
    /// Gets the library the notification is about, or <see langword="null"/> for the open one.
    /// </summary>
    public NotificationLibrary? Library { get; init; }

    /// <summary>
    /// Gets a value indicating whether the notification is about the app and not a library, e.g. an update.
    /// </summary>
    public bool IsAboutApp { get; init; }

    /// <summary>
    /// Gets the notification's entry in the history as it was added, with its ID and time, or <see langword="null"/> when
    /// it isn't kept. The notification service sets it.
    /// </summary>
    public NotificationEntry? Entry { get; init; }

    /// <summary>
    /// Gets the first line of the notification when the operating system shows it (E15-S03), or <see langword="null"/> to
    /// put <see cref="Message"/> there. Toasts and the history show only the message.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// Gets the text below <see cref="Title"/>, or <see langword="null"/> for <see cref="Message"/>.
    /// </summary>
    public string? Details { get; init; }

    /// <summary>
    /// Gets how long the work took that the notification tells the end of, or <see langword="null"/> when it isn't known.
    /// Results of short work stay in the app (D1350).
    /// </summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Gets a second button beside <see cref="Action"/>, e.g. Undo next to Try again (MFC-500).</summary>
    public NotificationAction? SecondAction { get; init; }
}

/// <summary>
/// A notification text that changes while it shows.
/// </summary>
/// <param name="initial">The first text.</param>
public sealed class NotificationText(string initial)
{
    private string value = initial;

    /// <summary>
    /// Raised on any thread when <see cref="Value"/> changed.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets or sets the text.
    /// </summary>
    public string Value
    {
        get => value;
        set
        {
            if (this.value != value)
            {
                this.value = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
