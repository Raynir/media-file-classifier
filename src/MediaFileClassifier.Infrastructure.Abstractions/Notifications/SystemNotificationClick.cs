namespace MediaFileClassifier.Infrastructure.Abstractions.Notifications;

/// <summary>
/// What the user clicked in a notification of the operating system. It comes from outside the app, so check that the
/// library and the entry exist before using them.
/// </summary>
/// <param name="EntryId">The entry of the notification history, or <see langword="null"/>.</param>
/// <param name="LibraryDirectory">The library's folder, or <see langword="null"/> for a notification of the app.</param>
/// <param name="Button">The index of the clicked button, or <see langword="null"/> for the notification itself.</param>
public sealed record SystemNotificationClick(Guid? EntryId, string? LibraryDirectory, int? Button);
