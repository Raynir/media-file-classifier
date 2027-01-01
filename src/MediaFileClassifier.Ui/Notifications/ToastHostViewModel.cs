using System.Collections.ObjectModel;
using Avalonia.Threading;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// The toasts in the corner of the main window (E15-S01-T01): at most <see cref="MaxVisible"/> at once, the newest
/// at the bottom. A full stack drops its oldest informational toast to make room; when it holds only warnings and
/// errors, the new notification waits until one is dismissed, so none is lost. Use it on the UI thread.
/// </summary>
public sealed class ToastHostViewModel : ViewModelBase
{
    /// <summary>
    /// The most toasts shown at once.
    /// </summary>
    public const int MaxVisible = 4;

    private readonly ObservableCollection<ToastViewModel> toasts = [];
    private readonly List<Notification> waiting = [];
    private readonly NotificationService service;
    private readonly NotificationActionRunner actions;
    private readonly TimeProvider clock;
    private readonly Action<Action> post;
    private readonly NotificationPanelState? panel;

    /// <summary>
    /// Initializes a new instance of the <see cref="ToastHostViewModel"/> class and starts the job notifications.
    /// </summary>
    /// <param name="service">Raises the notifications.</param>
    /// <param name="commands">Runs the toasts' actions.</param>
    /// <param name="clock">Clock, for the toasts' timers.</param>
    /// <param name="jobs">Raises the notifications for finished jobs; started here, so they exist once the window does.</param>
    /// <param name="post">Runs an action on the UI thread, or <see langword="null"/> for the Avalonia dispatcher.</param>
    /// <param name="actions">Runs the toasts' buttons, or <see langword="null"/> for commands only.</param>
    /// <param name="panel">
    /// Whether the notification panel is open: kept notifications then show there instead. <see langword="null"/> for
    /// no panel.
    /// </param>
    public ToastHostViewModel(
        NotificationService service,
        CommandRegistry commands,
        TimeProvider clock,
        JobNotifications jobs,
        Action<Action>? post = null,
        NotificationActionRunner? actions = null,
        NotificationPanelState? panel = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(jobs);

        this.service = service;
        this.actions = actions ?? new NotificationActionRunner(commands);
        this.clock = clock;
        this.post = post ?? (action => Dispatcher.UIThread.Post(action));
        Toasts = new ReadOnlyObservableCollection<ToastViewModel>(toasts);
        service.Raised += (_, notification) => Show(notification);
        service.Dismissed += (_, key) => Discard(key);
        jobs.Start();
        this.panel = panel;
        if (panel is not null)
        {
            panel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(NotificationPanelState.IsOpen) && panel.IsOpen)
                {
                    MoveToPanel();
                }
            };
        }
    }

    /// <summary>
    /// Gets the toasts on screen, oldest first.
    /// </summary>
    public ReadOnlyObservableCollection<ToastViewModel> Toasts { get; }

    /// <summary>
    /// Gets the number of notifications waiting for room.
    /// </summary>
    public int WaitingCount => waiting.Count;

    private void Show(Notification notification)
    {
        if (notification.Key is { } key)
        {
            // The same condition again replaces the earlier toast instead of piling up.
            Discard(key);
        }

        // It is in the panel on screen.
        if (panel is { IsOpen: true } && notification.Entry is not null)
        {
            ShowWaiting();
            return;
        }

        if (toasts.Count >= MaxVisible)
        {
            var oldestInformational = toasts.FirstOrDefault(toast => !toast.IsSticky);
            if (oldestInformational is null)
            {
                waiting.Add(notification);
                OnPropertyChanged(nameof(WaitingCount));
                return;
            }

            Remove(oldestInformational);
        }

        toasts.Add(new ToastViewModel(notification, clock, post, OnDismissed, RunActionAsync));
    }

    private void Discard(string key)
    {
        foreach (var same in toasts.Where(toast => toast.Notification.Key == key).ToList())
        {
            Remove(same);
        }

        waiting.RemoveAll(other => other.Key == key);
    }

    private void OnDismissed(ToastViewModel toast)
    {
        Remove(toast);
        if (toast.IsRead)
        {
            service.MarkRead(toast.Notification);
        }

        ShowWaiting();
    }

    // The panel shows the kept ones; their toasts go without being closed.
    private void MoveToPanel()
    {
        if (waiting.RemoveAll(notification => notification.Entry is not null) > 0)
        {
            OnPropertyChanged(nameof(WaitingCount));
        }

        foreach (var kept in toasts.Where(toast => toast.Notification.Entry is not null).ToList())
        {
            Remove(kept);
        }

        ShowWaiting();
    }

    private void ShowWaiting()
    {
        while (waiting.Count > 0 && toasts.Count < MaxVisible)
        {
            var next = waiting[0];
            waiting.RemoveAt(0);
            OnPropertyChanged(nameof(WaitingCount));
            Show(next);
        }
    }

    private void Remove(ToastViewModel toast)
    {
        if (toasts.Remove(toast))
        {
            toast.Dispose();
        }
    }

    private Task RunActionAsync(ToastViewModel toast)
    {
        // Before the action runs: it may close the app.
        service.MarkRead(toast.Notification);
        return toast.ChosenAction is { } action ? actions.RunAsync(action) : Task.CompletedTask;
    }
}
