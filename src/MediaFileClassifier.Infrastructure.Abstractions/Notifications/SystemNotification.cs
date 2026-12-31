namespace MediaFileClassifier.Infrastructure.Abstractions.Notifications;

/// <summary>
/// A notification that the operating system shows (E15-S03).
/// </summary>
/// <param name="Key">
/// What it is about, unique within its library: a new one with the same key replaces it, and it is taken back by it.
/// </param>
/// <param name="Title">The first, bold line.</param>
public sealed record SystemNotification(string Key, string Title)
{
    /// <summary>Gets the entry of the notification history it belongs to, or <see langword="null"/>. A click carries it.</summary>
    public Guid? EntryId { get; init; }

    /// <summary>Gets the details below the title, or <see langword="null"/>.</summary>
    public string? Details { get; init; }

    /// <summary>Gets the library's folder, or <see langword="null"/> for a notification of the app. A click carries it.</summary>
    public string? LibraryDirectory { get; init; }

    /// <summary>Gets the library's name for the last, small line, or <see langword="null"/>.</summary>
    public string? LibraryName { get; init; }

    /// <summary>Gets a value indicating whether it makes no sound.</summary>
    public bool IsSilent { get; init; }

    /// <summary>Gets the labels of its buttons. Only the first two are shown; a click carries the button's index.</summary>
    public IReadOnlyList<string> Buttons { get; init; } = [];
}
