using System.Globalization;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// The bell in the status bar, with the number of unread notifications (E15-S02-T02, D1349).
/// </summary>
public sealed partial class NotificationBellViewModel : ViewModelBase
{
    /// <summary>
    /// The highest count shown as a number; more shows as "99+".
    /// </summary>
    public const int MaxShownCount = 99;

    private readonly INotificationHistory history;
    private readonly NotificationPanelState state;
    private readonly Localizer localizer;
    private readonly CommandRegistry commands;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationBellViewModel"/> class.
    /// </summary>
    /// <param name="history">Counts the unread notifications.</param>
    /// <param name="state">Opens and closes the panel.</param>
    /// <param name="commands">Gives the shortcut for the tooltip.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="post">Runs an action on the UI thread, or <see langword="null"/> for the Avalonia dispatcher.</param>
    public NotificationBellViewModel(
        INotificationHistory history,
        NotificationPanelState state,
        CommandRegistry commands,
        Localizer localizer,
        Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(localizer);

        this.history = history;
        this.state = state;
        this.commands = commands;
        this.localizer = localizer;
        var toUi = post ?? (action => UiDispatch.Post(action));
        history.Changed += (_, _) => toUi(Update);
        localizer.Changed += (_, _) => Update();
        Update();
    }

    /// <summary>
    /// Gets the number of unread notifications.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    [NotifyPropertyChangedFor(nameof(CountText))]
    public partial int Count { get; private set; }

    /// <summary>
    /// Gets a value indicating whether an unread error is among them.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Icon))]
    public partial bool HasError { get; private set; }

    /// <summary>
    /// Gets a value indicating whether an unread warning is among them, and no error.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Icon))]
    public partial bool HasWarning { get; private set; }

    /// <summary>
    /// Gets the tooltip.
    /// </summary>
    [ObservableProperty]
    public partial string? ToolTip { get; private set; }

    /// <summary>
    /// Gets the accessible name: the tooltip without the shortcut.
    /// </summary>
    [ObservableProperty]
    public partial string? AccessibleName { get; private set; }

    /// <summary>
    /// Gets a value indicating whether anything is unread.
    /// </summary>
    public bool HasUnread => Count > 0;

    /// <summary>
    /// Gets the count as shown next to the bell.
    /// </summary>
    public string CountText => Count > MaxShownCount
        ? string.Create(CultureInfo.CurrentCulture, $"{MaxShownCount}+")
        : Count.ToString(CultureInfo.CurrentCulture);

    /// <summary>
    /// Gets the bell, with a "!" while an unread warning or error is among the notifications.
    /// </summary>
    public Geometry? Icon =>
        Application.Current?.TryGetResource(HasError || HasWarning ? "Icon.BellAlert" : "Icon.Bell", null, out var resource) == true
            ? resource as Geometry
            : null;

    private void Update()
    {
        var unread = history.Entries.Where(entry => !entry.IsRead).ToList();
        var errors = unread.Count(entry => entry.Severity == NotificationSeverity.Error);
        var warnings = unread.Count(entry => entry.Severity == NotificationSeverity.Warning);
        Count = unread.Count;
        HasError = errors > 0;
        HasWarning = errors == 0 && warnings > 0;

        if (unread.Count == 0)
        {
            AccessibleName = localizer.Get("Notifications_Title");
            ToolTip = commands.TryGet(NotificationCommands.Toggle, out var command) ? command.ToolTip : AccessibleName;
            return;
        }

        var text = Counted(unread.Count, "Notifications_Unread");
        if (errors > 0)
        {
            text += Counted(errors, "Notifications_Errors");
        }
        else if (warnings > 0)
        {
            text += Counted(warnings, "Notifications_Warnings");
        }

        ToolTip = AccessibleName = text;
    }

    private string Counted(int count, string key) =>
        count == 1 ? localizer.Get(key + "_One") : localizer.Format(key + "_Many", count);

    [RelayCommand]
    private void Toggle() => state.Toggle();
}
