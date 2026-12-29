using System.Collections.Concurrent;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Sidecars;
using MediatR;

namespace MediaFileClassifier.Infrastructure.Tests.Sidecars;

/// <summary>
/// Keeps the items that were announced to need a sidecar.
/// </summary>
internal sealed class RecordedSidecarNeeds : INotificationHandler<SidecarsNeeded>
{
    private readonly ConcurrentQueue<Id<MediaItem>> items = new();

    public IReadOnlyList<Id<MediaItem>> Items => [.. items];

    public int Requests { get; private set; }

    public Task Handle(SidecarsNeeded notification, CancellationToken cancellationToken)
    {
        Requests++;
        foreach (var item in notification.ItemIds)
        {
            items.Enqueue(item);
        }

        return Task.CompletedTask;
    }
}
