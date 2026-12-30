using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// One entry in the notification panel (E15-S02-T02).
/// </summary>
public sealed partial class NotificationRowViewModel : ObservableObject
{
    private readonly Action<NotificationRowViewModel> remove;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationRowViewModel"/> class.
    /// </summary>
    /// <param name="entry">The entry. Its time, severity and text never change.</param>
    /// <param name="remove">Removes the entry.</param>
    public NotificationRowViewModel(NotificationEntry entry, Action<NotificationRowViewModel> remove)
    {
        ArgumentNullException.ThrowIfNull(entry);

        Id = entry.Id;
        Severity = entry.Severity;
        Message = entry.Message;
        this.remove = remove;
    }

    /// <summary>
    /// Gets the entry's ID.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Gets the severity.
    /// </summary>
    public NotificationSeverity Severity { get; }

    /// <summary>
    /// Gets the text.
    /// </summary>
    public string Message { get; }

    /// <summary>
    /// Gets a value indicating whether this is a warning.
    /// </summary>
    public bool IsWarning => Severity == NotificationSeverity.Warning;

    /// <summary>
    /// Gets a value indicating whether this is an error.
    /// </summary>
    public bool IsError => Severity == NotificationSeverity.Error;

    /// <summary>
    /// Gets the severity's icon, the same as on the toasts.
    /// </summary>
    public Geometry? Icon =>
        Application.Current?.TryGetResource(Severity is NotificationSeverity.Warning or NotificationSeverity.Error ? "Icon.Status.Error" : "Icon.Info", null, out var resource) == true
            ? resource as Geometry
            : null;

    /// <summary>
    /// Gets the day above the entry, when it is the day's first one.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDayHeader))]
    public partial string? DayHeader { get; set; }

    /// <summary>
    /// Gets a value indicating whether a day header is above the entry.
    /// </summary>
    public bool HasDayHeader => DayHeader is not null;

    /// <summary>
    /// Gets or sets the time.
    /// </summary>
    [ObservableProperty]
    public partial string? Time { get; set; }

    /// <summary>
    /// Gets or sets the full date and time, for the time's tooltip.
    /// </summary>
    [ObservableProperty]
    public partial string? FullTime { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the entry was unread while the panel was open.
    /// </summary>
    [ObservableProperty]
    public partial bool IsMarked { get; set; }

    /// <summary>
    /// Gets or sets what a screen reader says.
    /// </summary>
    [ObservableProperty]
    public partial string? AccessibleName { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the entry is the one Tab stops at.
    /// </summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    /// <summary>
    /// Gets or sets the buttons.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<NotificationRowActionViewModel> Actions { get; set; } = [];

    partial void OnIsCurrentChanged(bool value) => SetTabStops();

    partial void OnActionsChanged(IReadOnlyList<NotificationRowActionViewModel> value) => SetTabStops();

    private void SetTabStops()
    {
        foreach (var action in Actions)
        {
            action.IsTabStop = IsCurrent;
        }
    }

    [RelayCommand]
    private void Remove() => remove(this);
}
