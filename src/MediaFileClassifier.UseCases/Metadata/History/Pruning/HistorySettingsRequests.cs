using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Metadata.History.Pruning;

/// <summary>
/// Reads how the open library keeps its edit history.
/// </summary>
public sealed record GetHistorySettingsQuery : IRequest<HistorySettings?>;

/// <summary>
/// How a library keeps its edit history.
/// </summary>
/// <param name="Retention">How long.</param>
/// <param name="StartedAt">When the history starts: the library's creation or upgrade, or the last time it was cleared.</param>
public sealed record HistorySettings(HistoryRetention Retention, DateTimeOffset StartedAt);

/// <summary>
/// Measures the space the edit history takes, in bytes. It reads the whole history, so it's a request of its own.
/// </summary>
public sealed record GetHistorySizeQuery : IRequest<long>;

/// <summary>
/// Counts the changed values a shorter retention or clearing would delete, for the question before it.
/// </summary>
/// <param name="Retention">The new retention, or <see langword="null"/> for clearing.</param>
public sealed record CountPrunableHistoryQuery(HistoryRetention? Retention) : IRequest<int>;

/// <summary>
/// Changes how long the history is kept, and deletes what is too old now.
/// </summary>
/// <param name="Retention">The retention.</param>
public sealed record SetHistoryRetentionCommand(HistoryRetention Retention) : IRequest;

/// <summary>
/// Deletes the whole history but operations that are running. It starts anew now.
/// </summary>
public sealed record ClearHistoryCommand : IRequest;

/// <summary>
/// Handles the requests of the edit history setting.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="clock">Clock.</param>
/// <param name="pruner">Deletes the history.</param>
public sealed class HistorySettingsHandlers(ILibrarySession session, TimeProvider clock, MetadataHistoryPruner pruner)
    : IRequestHandler<GetHistorySettingsQuery, HistorySettings?>,
        IRequestHandler<GetHistorySizeQuery, long>,
        IRequestHandler<CountPrunableHistoryQuery, int>,
        IRequestHandler<SetHistoryRetentionCommand>,
        IRequestHandler<ClearHistoryCommand>
{
    /// <inheritdoc />
    public Task<HistorySettings?> Handle(GetHistorySettingsQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(session.Current?.Library is { } library ? new HistorySettings(library.Settings.HistoryRetention, library.HistoryStartedAt) : null);

    /// <inheritdoc />
    public async Task<long> Handle(GetHistorySizeQuery request, CancellationToken cancellationToken) =>
        session.Current is { } library ? await library.MetadataHistory.GetSizeAsync(cancellationToken).ConfigureAwait(false) : 0;

    /// <inheritdoc />
    public async Task<int> Handle(CountPrunableHistoryQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var cutoff = request.Retention?.CutoffAt(clock.GetUtcNow());
        return session.Current is not { } library || (request.Retention is not null && cutoff is null)
            ? 0
            : await library.MetadataHistory.CountPrunableAsync(cutoff, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task Handle(SetHistoryRetentionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Retention))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Retention, "Unknown retention.");
        }

        if (session.Current is { } library && library.Library.Settings.HistoryRetention != request.Retention)
        {
            await library.UpdateSettingsAsync(settings => settings with { HistoryRetention = request.Retention }, cancellationToken).ConfigureAwait(false);
            await pruner.PruneAsync(library, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task Handle(ClearHistoryCommand request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return;
        }

        // The date first: with the deletion stopped half-way the history is gone already.
        library.Library.RestartHistory(clock.GetUtcNow());
        await library.UpdateLibraryAsync(library.Library, cancellationToken).ConfigureAwait(false);
        await pruner.ClearAsync(library, cancellationToken).ConfigureAwait(false);
    }
}
