using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediatR;

namespace MediaFileClassifier.UseCases.Models.Speech;

/// <summary>
/// Reads the speech model choice for the model settings (E06-S09-T05, D891).
/// </summary>
public sealed record GetSpeechModelStateQuery : IRequest<SpeechModelState>;

/// <summary>
/// The speech model choice.
/// </summary>
/// <param name="ModelId">The model ID of the size in use, or <see langword="null"/> when none is.</param>
/// <param name="RecommendedModelId">The model ID of the size recommended for this computer.</param>
/// <param name="OtherModelVideos">How many videos of the open library were transcribed with another size.</param>
public sealed record SpeechModelState(string? ModelId, string RecommendedModelId, int OtherModelVideos);

/// <summary>
/// Handles <see cref="GetSpeechModelStateQuery"/>.
/// </summary>
/// <param name="settings">The settings store.</param>
/// <param name="session">The library session.</param>
/// <param name="registry">The provider registry.</param>
/// <param name="hardware">The detected hardware, or <see langword="null"/>.</param>
public sealed class GetSpeechModelStateQueryHandler(ISettingsStore settings, ILibrarySession session, IAiProviderRegistry registry, IHardwareInfo? hardware = null)
    : IRequestHandler<GetSpeechModelStateQuery, SpeechModelState>
{
    /// <inheritdoc />
    public async Task<SpeechModelState> Handle(GetSpeechModelStateQuery request, CancellationToken cancellationToken)
    {
        var chosen = settings.Get(SpeechSettings.Model);
        var other = session.Current is { } library
            ? (await SpeechOutdated.FindAsync(library, registry, cancellationToken).ConfigureAwait(false)).Count
            : 0;
        return new SpeechModelState(
            chosen.Length == 0 ? null : chosen,
            SpeechModels.RecommendedFor(hardware?.Profile.TotalMemoryBytes ?? long.MaxValue),
            other);
    }
}
