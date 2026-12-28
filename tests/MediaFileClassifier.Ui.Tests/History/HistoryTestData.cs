using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Metadata.History.GetItemHistory;
using MediaFileClassifier.UseCases.Metadata.History.Pruning;
using MediaFileClassifier.UseCases.Metadata.History.RestoreFromHistory;
using MediaFileClassifier.UseCases.Metadata.UndoOperation;

namespace MediaFileClassifier.Ui.Tests.History;

internal static class HistoryTestData
{
    public static readonly Id<MediaItem> Item = Id<MediaItem>.New();

    public static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    public static MetadataState Text(MetadataChangeSource source, string text) => new(source, FieldValue.FromText(text));

    public static ItemHistoryValue Field(
        DescriptiveField field,
        string was,
        string now,
        HistoryRestoreState state = HistoryRestoreState.Available) =>
        new(MetadataKey.Of(field), Text(MetadataChangeSource.AI, was), Text(MetadataChangeSource.Edited, now), state, null);

    public static ItemHistoryValue Tag(string name, MetadataState before, MetadataState after) =>
        new(MetadataKey.Of(TagName.From(name)), before, after, HistoryRestoreState.Available, null);

    public static ItemHistoryEntry Entry(MetadataOperationKind kind, params ItemHistoryValue[] values) =>
        new(
            new MetadataLogOperation { OperationId = Id<MetadataOperation>.New(), Kind = kind, ItemCount = 1 },
            Now,
            null,
            false,
            values);
}

internal sealed class HistorySender : FakeSender
{
    public List<ItemHistoryEntry> Entries { get; } = [];

    /// <summary>Gets or sets the cursor of the first page; a read with it returns <see cref="Older"/>.</summary>
    public long? Next { get; set; }

    public List<ItemHistoryEntry> Older { get; } = [];

    public HistoryRestorePreview? Preview { get; set; }

    public HistoryRestoreResult? Result { get; set; }

    public Exception? Failure { get; set; }

    public Exception? PreviewFailure { get; set; }

    public MetadataUndoCounts Undone { get; set; } = MetadataUndoCounts.None;

    public int Reads { get; private set; }

    public List<RestoreFromHistoryCommand> Restores { get; } = [];

    public List<UndoMetadataOperationCommand> Undos { get; } = [];

    protected override object? Handle(object request)
    {
        switch (request)
        {
            case GetItemHistoryQuery query:
                Reads++;
                return Failure is { } failure ? throw failure
                    : query.Before is null ? new ItemHistoryPage([.. Entries], Next)
                    : new ItemHistoryPage([.. Older], null);
            case GetHistorySettingsQuery:
                return null;
            case PreviewHistoryRestoreQuery:
                return PreviewFailure is { } unread ? throw unread : Preview;
            case RestoreFromHistoryCommand restore:
                Restores.Add(restore);
                return Failure is { } refused ? throw refused : Result;
            case UndoMetadataOperationCommand undo:
                Undos.Add(undo);
                return Undone;
            default:
                return base.Handle(request);
        }
    }
}

internal sealed class HistoryNotifications : INotificationService
{
    public List<Notification> Raised { get; } = [];

    public void Notify(Notification notification) => Raised.Add(notification);
}
