using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.CustomFields;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Metadata;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// What the import job and the later resolving of its matches share (E07-S09-T03): the options of a merge, from the models
/// installed here, and the queueing and announcing of what a merge changed.
/// </summary>
/// <param name="registry">The AI providers, for the installed embedding models.</param>
/// <param name="sender">Sends the analysis command.</param>
/// <param name="publisher">Tells the views what changed.</param>
/// <param name="logger">Logger.</param>
/// <param name="models">Tells whether the search model's files are installed, or <c>null</c> where there are none.</param>
public sealed class PackageMergeSupport(
    IAiProviderRegistry registry,
    ISender sender,
    IPublisher publisher,
    ILogger<PackageMergeSupport> logger,
    IModelAvailability? models = null)
{
    /// <summary>
    /// Builds the options of a merge into the library.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="includeLibraryData">Whether collections and saved searches are merged too: the import does, matches
    /// confirmed later don't.</param>
    /// <param name="mapFilters">Rewrites a saved search's filters, or <c>null</c> to leave them.</param>
    /// <param name="committing">Called right before the merge commits, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The options and the search model they use.</returns>
    internal async Task<MergeSetup> CreateOptionsAsync(
        IOpenLibrary library,
        bool includeLibraryData,
        Func<string, IReadOnlyDictionary<Guid, Guid>, PackageFilterMapping>? mapFilters,
        Action? committing,
        CancellationToken cancellationToken)
    {
        var installed = await GetInstalledModelsAsync(cancellationToken).ConfigureAwait(false);
        var searchModel = await FindSearchModelAsync(library, installed, cancellationToken).ConfigureAwait(false);
        var options = new PackageMergeOptions
        {
            IsBuiltInFieldName = CustomFieldValidator.IsBuiltIn,
            IncludeLibraryData = includeLibraryData,
            IsInstalled = registration => installed.Any(model => SearchModels.Matches(model, registration)),
            IsSearchModel = searchModel is { } search ? registration => SearchModels.Matches(search, registration) : null,
            MapFilters = mapFilters ?? ((filters, _) => new PackageFilterMapping(filters, 0)),
            Committing = committing,
        };
        return new MergeSetup(options, searchModel);
    }

    /// <summary>
    /// Queues the embedding of the merged items that need it and tells the views which items changed. A failure is logged,
    /// not thrown: the merge itself is complete.
    /// </summary>
    /// <param name="merge">What the merge did.</param>
    /// <param name="scheduler">The job scheduler of the library that was merged into.</param>
    /// <returns>A task that completes when it's done.</returns>
    public async Task AnnounceAsync(PackageMergeResult merge, IJobScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(merge);

        try
        {
            if (merge.ItemsToEmbed.Count > 0)
            {
                await sender.Send(new AnalyzeItemsCommand(merge.ItemsToEmbed, [AnalyzerKeys.Embedding]) { Scheduler = scheduler }, CancellationToken.None).ConfigureAwait(false);
            }

            if (merge.LibraryData is { CustomFieldsAdded: > 0 } or { CustomFieldChoicesAdded: > 0 })
            {
                await publisher.Publish(new CustomFieldsChanged(), CancellationToken.None).ConfigureAwait(false);
            }

            IReadOnlyList<Id<MediaItem>> changed = merge.ChangedItemIds;
            if (changed.Count > 0)
            {
                var change = ItemMetadataChange.Fields | ItemMetadataChange.Tags | ItemMetadataChange.Analysis;
                if (merge.Changes.Any(item => item.Kinds.HasFlag(PackageItemChangeKinds.Favorite)))
                {
                    change |= ItemMetadataChange.Favorite;
                }

                if (merge.Changes.Any(item => item.Kinds.HasFlag(PackageItemChangeKinds.CustomFields)))
                {
                    change |= ItemMetadataChange.CustomFields;
                }

                await publisher.Publish(
                    new ItemsMetadataChanged(changed, change) { Fields = Enum.GetValues<DescriptiveField>().ToHashSet() },
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            // The import itself is complete; the items can be embedded from Maintenance and views refresh later.
            logger.LogError(exception, "Couldn't queue or announce the imported items");
        }
    }

    /// <summary>
    /// Tells the views that items changed after a conflict took the package's value. A failure is logged, not thrown.
    /// </summary>
    /// <param name="changed">The changed items.</param>
    /// <returns>A task that completes when it's done.</returns>
    public async Task AnnounceChangedAsync(IReadOnlyList<Id<MediaItem>> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (changed.Count == 0)
        {
            return;
        }

        try
        {
            await publisher.Publish(
                new ItemsMetadataChanged(changed, ItemMetadataChange.Fields | ItemMetadataChange.Tags | ItemMetadataChange.Favorite | ItemMetadataChange.CustomFields)
                {
                    Fields = Enum.GetValues<DescriptiveField>().ToHashSet(),
                },
                CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogError(exception, "Couldn't announce the items that took the package's values");
        }
    }

    internal async Task<IReadOnlyList<ModelIdentity>> GetInstalledModelsAsync(CancellationToken cancellationToken) =>
        models is not null && await models.IsInstalledAsync(ModelPurpose.Embedding, cancellationToken).ConfigureAwait(false)
            ? [.. registry.GetProviders<IImageEmbeddingProvider>().Select(provider => provider.Model)
                .Concat(registry.GetProviders<ITextEmbeddingProvider>().Select(provider => provider.Model))
                .Distinct()]
            : [];

    // The library's search model while it's installed, else the one new embeddings are made with; null without either.
    private async Task<ModelIdentity?> FindSearchModelAsync(IOpenLibrary library, IReadOnlyList<ModelIdentity> installed, CancellationToken cancellationToken)
    {
        if (installed.Count == 0)
        {
            return null;
        }

        var settings = library.Library.Settings;
        if (settings.ActiveSearchModelId is { } active)
        {
            var registrations = await library.Models.GetAllAsync(cancellationToken).ConfigureAwait(false);
            if (registrations.FirstOrDefault(registration => registration.Id == active) is { } current
                && installed.FirstOrDefault(model => SearchModels.Matches(model, current)) is { } model)
            {
                return model;
            }
        }

        return SearchModels.FindCurrentEmbedder(registry, settings)?.Model;
    }
}

/// <summary>
/// Merge options and the search model they were made with.
/// </summary>
/// <param name="Options">The options.</param>
/// <param name="SearchModel">The search model, or <c>null</c> when there is none.</param>
internal sealed record MergeSetup(PackageMergeOptions Options, ModelIdentity? SearchModel);
