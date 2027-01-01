using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// A button of an entry in the notification panel.
/// </summary>
public sealed partial class NotificationRowActionViewModel : ObservableObject
{
    private readonly Func<NotificationAction, Task> run;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationRowActionViewModel"/> class.
    /// </summary>
    /// <param name="action">The button.</param>
    /// <param name="run">Runs it.</param>
    public NotificationRowActionViewModel(NotificationAction action, Func<NotificationAction, Task> run)
    {
        ArgumentNullException.ThrowIfNull(action);

        Action = action;
        this.run = run;
    }

    /// <summary>
    /// Gets the button.
    /// </summary>
    public NotificationAction Action { get; }

    /// <summary>
    /// Gets the label.
    /// </summary>
    public string Label => Action.Label;

    /// <summary>
    /// Gets why the button is off, or <see langword="null"/> while it works.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial string? DisabledReason { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Tab stops here: its entry is the current one.
    /// </summary>
    [ObservableProperty]
    public partial bool IsTabStop { get; set; }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunAsync() => run(Action);

    private bool CanRun() => DisabledReason is null;
}
