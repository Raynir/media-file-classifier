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
