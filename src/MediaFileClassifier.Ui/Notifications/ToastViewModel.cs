using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// One toast on screen (E15-S01-T01). Informational toasts dismiss themselves after <see cref="AutoDismissAfter"/>,
/// pausing while the pointer or the keyboard focus is on them. Warnings and errors stay until they're dismissed.
/// </summary>
public sealed partial class ToastViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// How long an informational toast stays.
    /// </summary>
    public static readonly TimeSpan AutoDismissAfter = TimeSpan.FromSeconds(6);

    private readonly Action<ToastViewModel> dismiss;
    private readonly Func<ToastViewModel, Task> runAction;
    private readonly ITimer? timer;
    private readonly Action<Action> post;
    private bool pointerOver;
    private bool focused;
    private bool actionRan;
    private bool closed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ToastViewModel"/> class and starts its timer.
    /// </summary>
    /// <param name="notification">What to show.</param>
    /// <param name="clock">Clock, for the timer.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    /// <param name="dismiss">Removes the toast.</param>
    /// <param name="runAction">Runs the toast's action.</param>
    public ToastViewModel(
        Notification notification,
        TimeProvider clock,
        Action<Action> post,
        Action<ToastViewModel> dismiss,
        Func<ToastViewModel, Task> runAction)
    {
        Notification = notification;
        this.dismiss = dismiss;
        this.runAction = runAction;
        this.post = post;
        if (notification.LiveMessage is { } live)
        {
            live.Changed += OnLiveMessageChanged;
        }

        if (!IsSticky)
        {
            timer = clock.CreateTimer(_ => post(() => dismiss(this)), null, AutoDismissAfter, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Gets the notification.
    /// </summary>
    public Notification Notification { get; }

    /// <summary>
    /// Gets the text.
    /// </summary>
    public string Message => Notification.LiveMessage?.Value ?? Notification.Message;

    /// <summary>
    /// Gets the severity.
    /// </summary>
    public NotificationSeverity Severity => Notification.Severity;

    /// <summary>
    /// Gets the icon geometry from <c>Theming/Icons.axaml</c>, or <see langword="null"/> where there's no application.
    /// </summary>
    public Geometry? Icon =>
        Application.Current?.TryGetResource(Notification.IsInformational ? "Icon.Info" : "Icon.Status.Error", null, out var resource) == true
            ? resource as Geometry
            : null;

    /// <summary>
    /// Gets the action button's text, or <see langword="null"/> when there's no action.
    /// </summary>
    public string? ActionLabel => Notification.Action?.Label;

    /// <summary>
    /// Gets a value indicating whether the toast has an action.
    /// </summary>
    public bool HasAction => Notification.Action is not null;

    /// <summary>Gets the second action's label.</summary>
    public string? SecondActionLabel => Notification.SecondAction?.Label;

    /// <summary>Gets a value indicating whether there's a second action button.</summary>
    public bool HasSecondAction => Notification.SecondAction is not null;

    /// <summary>Gets the action whose button was pressed.</summary>
    internal NotificationAction? ChosenAction { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the user closed the toast or used a button of it. One that goes away by itself
    /// hasn't been read (D1347).
    /// </summary>
    internal bool IsRead { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the toast stays until it's dismissed.
    /// </summary>
    public bool IsSticky => !Notification.IsInformational || Notification.Sticky;

    /// <summary>
    /// Gets a value indicating whether the toast is a warning.
    /// </summary>
    public bool IsWarning => Severity == NotificationSeverity.Warning;

    /// <summary>
    /// Gets a value indicating whether the toast is an error.
    /// </summary>
    public bool IsError => Severity == NotificationSeverity.Error;

    /// <summary>
    /// Tells the toast whether the pointer is on it. The timer stops while the pointer or the focus is on the toast.
    /// </summary>
    /// <param name="isOver"><see langword="true"/> while the pointer is over the toast.</param>
    public void SetPointerOver(bool isOver)
    {
        pointerOver = isOver;
        UpdateTimer();
    }

    /// <summary>
    /// Tells the toast whether the focus is inside it.
    /// </summary>
    /// <param name="hasFocus"><see langword="true"/> while the focus is inside the toast.</param>
    public void SetFocusWithin(bool hasFocus)
    {
        focused = hasFocus;
        UpdateTimer();
    }

    /// <summary>
    /// Removes the toast for the user (× or Esc). Its timer removes it without this.
    /// </summary>
    [RelayCommand]
    public void Dismiss()
    {
        IsRead = true;

        // Closed by the user (× or Esc), not by its action: tell the sender once.
        if (!actionRan && !closed && IsSticky)
        {
            closed = true;
            Notification.Closed?.Invoke();
        }

        dismiss(this);
    }

    /// <summary>
    /// Runs the action, then removes the toast.
    /// </summary>
    /// <returns>A task that completes when the action has run.</returns>
    [RelayCommand]
    public Task RunActionAsync() => RunAsync(Notification.Action);

    /// <summary>
    /// Runs the second action, then closes the toast.
    /// </summary>
    /// <returns>A task that completes when the action did.</returns>
    [RelayCommand]
    public Task RunSecondActionAsync() => RunAsync(Notification.SecondAction);

    private async Task RunAsync(NotificationAction? action)
    {
        ChosenAction = action;
        actionRan = true;
        try
        {
            await runAction(this);
        }
        finally
        {
            Dismiss();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        timer?.Dispose();
        if (Notification.LiveMessage is { } live)
        {
            live.Changed -= OnLiveMessageChanged;
        }
    }

    private void OnLiveMessageChanged(object? sender, EventArgs e) => post(() => OnPropertyChanged(nameof(Message)));

    // Paused while either holds it; the full time starts again once both let go.
    private void UpdateTimer() => timer?.Change(pointerOver || focused ? Timeout.InfiniteTimeSpan : AutoDismissAfter, Timeout.InfiniteTimeSpan);
}
