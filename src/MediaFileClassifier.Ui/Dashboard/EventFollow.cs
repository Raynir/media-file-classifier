namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// Follows one event for <see cref="DashboardElement.Follow"/>, until disposed.
/// </summary>
public sealed class EventFollow : IDisposable
{
    private readonly Action<EventHandler> remove;
    private readonly EventHandler handler;

    /// <summary>
    /// Initializes a new instance of the <see cref="EventFollow"/> class and starts following.
    /// </summary>
    /// <param name="add">Adds the handler to the event.</param>
    /// <param name="remove">Removes it.</param>
    /// <param name="ask">What runs when the event is raised.</param>
    public EventFollow(Action<EventHandler> add, Action<EventHandler> remove, Action ask)
    {
        ArgumentNullException.ThrowIfNull(add);
        this.remove = remove;
        handler = (_, _) => ask();
        add(handler);
    }

    /// <inheritdoc />
    public void Dispose() => remove(handler);
}
