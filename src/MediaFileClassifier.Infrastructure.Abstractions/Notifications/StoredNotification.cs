namespace MediaFileClassifier.Infrastructure.Abstractions.Notifications;

/// <summary>
/// One entry of the notification history as it is stored (E15-S02, D1346).
/// </summary>
/// <param name="Id">Its ID, unique across all histories.</param>
/// <param name="At">When it was raised.</param>
/// <param name="Severity">Its severity's name.</param>
/// <param name="Message">The text as it was shown.</param>
/// <param name="Buttons">The buttons that still work after a restart (D1348).</param>
public sealed record StoredNotification(Guid Id, DateTimeOffset At, string Severity, string Message, IReadOnlyList<StoredNotificationButton> Buttons)
{
    /// <summary>Gets what the notification is about, or <see langword="null"/>: a new one with the same key replaces it.</summary>
    public string? Key { get; init; }

    /// <summary>Gets a value indicating whether the user has read it (D1347).</summary>
    public bool IsRead { get; init; }

    /// <summary>Gets the folder the library was in, or <see langword="null"/> for an entry of the app.</summary>
    public string? LibraryDirectory { get; init; }

    /// <inheritdoc />
    public bool Equals(StoredNotification? other) =>
        other is not null
        && (Id, At, Severity, Message, Key, IsRead, LibraryDirectory)
            == (other.Id, other.At, other.Severity, other.Message, other.Key, other.IsRead, other.LibraryDirectory)
        && Buttons.SequenceEqual(other.Buttons);

    /// <inheritdoc />
    public override int GetHashCode() => Id.GetHashCode();
}

/// <summary>
/// A lasting button of a stored notification: it runs a command or shows a file in the file manager.
/// </summary>
/// <param name="Label">The button's text as it was shown.</param>
/// <param name="CommandId">The application command it runs, or <see langword="null"/>.</param>
/// <param name="FilePath">The file it shows, or <see langword="null"/>.</param>
public sealed record StoredNotificationButton(string Label, string? CommandId = null, string? FilePath = null);
