namespace MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

/// <summary>
/// The groups of the Filters flyout, in the order they show (D1193).
/// </summary>
public enum FilterGroup
{
    /// <summary>What the file is: type, format, shape, length and size.</summary>
    Media,

    /// <summary>When it was taken or added.</summary>
    Dates,

    /// <summary>What is in it.</summary>
    Content,

    /// <summary>Where it is, or was taken.</summary>
    Places,

    /// <summary>Its state. A filter that names no group goes here.</summary>
    Status,

    /// <summary>The library's own fields.</summary>
    Custom,
}
