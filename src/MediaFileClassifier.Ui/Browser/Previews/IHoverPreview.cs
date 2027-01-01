using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Browser.Previews;

/// <summary>
/// A loaded preview of one item, playing over its tile's picture (E14-S09). Disposing it stops it and lets go of what
/// it holds.
/// </summary>
public interface IHoverPreview : IDisposable
{
    /// <summary>
    /// Gets what to draw where the thumbnail is. The grid places it under the tile's badges and keeps it from taking
    /// pointer events; it covers the thumbnail, so it paints its own background.
    /// </summary>
    Control View { get; }
}
