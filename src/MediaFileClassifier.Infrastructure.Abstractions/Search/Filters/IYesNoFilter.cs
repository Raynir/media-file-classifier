namespace MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

/// <summary>
/// A boolean filter that is a switch rather than a fact about an item: it shows as a tick box. Every other boolean
/// filter shows Any, Yes and No (D1192), so its <c>false</c> must mean "No".
/// </summary>
public interface ITickBoxFilter;

/// <summary>
/// A boolean filter whose "No" needs a line of explanation under the switch.
/// </summary>
public interface IFilterNoNote
{
    /// <summary>
    /// Gets the resource key of the line.
    /// </summary>
    string NoNoteKey { get; }
}
