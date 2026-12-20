using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediatR;

namespace MediaFileClassifier.UseCases.Models.Speech;

/// <summary>
/// Queues the videos that another speech size transcribed, to be transcribed again with the size in use (E06-S09-T05).
/// Only the transcript analyzer runs, not the frames or the other analyzers again.
/// </summary>
/// <param name="Staged">Whether the results wait for review instead of replacing the current ones.</param>
public sealed record RetranscribeVideosCommand(bool Staged = false) : IRequest<AnalyzeScopeResult>;

/// <summary>
/// Handles <see cref="RetranscribeVideosCommand"/>.
/// </summary>
/// <param name="session">The library session.</param>
/// <param name="registry">The provider registry.</param>
/// <param name="sender">Sends the analysis request.</param>
public sealed class RetranscribeVideosCommandHandler(ILibrarySession session, IAiProviderRegistry registry, ISender sender)
    : IRequestHandler<RetranscribeVideosCommand, AnalyzeScopeResult>
{
    /// <inheritdoc />
    public async Task<AnalyzeScopeResult> Handle(RetranscribeVideosCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return new AnalyzeScopeResult(null, 0);
        }

        var items = await SpeechOutdated.FindAsync(library, registry, cancellationToken).ConfigureAwait(false);
        return items.Count == 0
            ? new AnalyzeScopeResult(null, 0)
            : await sender.Send(new AnalyzeScopeCommand(AnalysisScope.Items(items), SpeechOutdated.Analyzers, Staged: request.Staged), cancellationToken).ConfigureAwait(false);
    }
}
