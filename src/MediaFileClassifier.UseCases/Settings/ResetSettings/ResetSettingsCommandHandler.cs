using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediatR;

namespace MediaFileClassifier.UseCases.Settings.ResetSettings;

/// <summary>
/// Handles <see cref="ResetSettingsCommand"/>.
/// </summary>
/// <param name="registry">The registered settings.</param>
/// <param name="store">The setting values.</param>
public sealed class ResetSettingsCommandHandler(SettingRegistry registry, ISettingsStore store) : IRequestHandler<ResetSettingsCommand>
{
    /// <inheritdoc />
    public Task Handle(ResetSettingsCommand request, CancellationToken cancellationToken)
    {
        var settings = request.Category is null ? registry.All : registry.InCategory(request.Category);

        // Shown by its own section of the Search page rather than a generated editor, so it isn't in the registry.
        if (request.Category is null or SettingCategories.Search)
        {
            settings = [.. settings, Search.History.SearchHistorySettings.RememberRecent];
        }

        store.Reset(settings);
        return Task.CompletedTask;
    }
}
