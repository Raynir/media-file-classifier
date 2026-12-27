using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Stores the tag rules in <c>tag_rule</c>.
/// </summary>
/// <param name="connections">Library connections.</param>
/// <param name="writer">Library writer.</param>
/// <param name="logger">Logger.</param>
internal sealed partial class TagRuleRepository(LibraryConnectionFactory connections, LibraryWriter writer, ILogger<TagRuleRepository> logger) : ITagRuleRepository
{
    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public Task<TagRuleSet> GetAsync(CancellationToken cancellationToken = default) => connections.ReadAsync(LoadAsync, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<TagRuleChange>> UpdateAsync(Func<TagRuleSet, TagRuleSet> change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);

        var changes = await writer.ExecuteAsync((db, token) => UpdateAsync(db, change, token), cancellationToken).ConfigureAwait(false);
        if (changes.Count > 0)
        {
            RaiseChanged();
        }

        return changes;
    }

    /// <summary>
    /// Loads the rules within a read or write.
    /// </summary>
    /// <param name="db">The context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rules.</returns>
    internal static async Task<TagRuleSet> LoadAsync(LibraryDbContext db, CancellationToken cancellationToken)
    {
        var rules = await db.TagRules.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return rules.Count == 0 ? TagRuleSet.Empty : new TagRuleSet(rules);
    }

    /// <summary>
    /// Changes the rules within a write. The caller raises <see cref="Changed"/> after it.
    /// </summary>
    /// <param name="db">The context.</param>
    /// <param name="change">The change.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What changed.</returns>
    internal static async Task<IReadOnlyList<TagRuleChange>> UpdateAsync(LibraryDbContext db, Func<TagRuleSet, TagRuleSet> change, CancellationToken cancellationToken)
    {
        var before = await LoadAsync(db, cancellationToken).ConfigureAwait(false);
        var changes = before.ChangesTo(change(before));
        if (changes.Count == 0)
        {
            return changes;
        }

        var keys = changes.Select(changed => TagKeyGenerator.KeyOf(changed.Source)).ToList();
        await db.TagRules.Where(rule => keys.Contains(EF.Property<string>(rule, TagKeyGenerator.Property))).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        db.TagRules.AddRange(changes.Where(changed => changed.After is not null).Select(changed => changed.After!));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return changes;
    }

    /// <summary>
    /// Raises <see cref="Changed"/>.
    /// </summary>
    internal void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The rules are stored: a listener's error must not look like a failed write.
            LogListenerFailed(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A listener to tag rule changes failed")]
    private partial void LogListenerFailed(Exception exception);
}
