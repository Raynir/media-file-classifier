using Avalonia.Controls;
using Avalonia.Labs.AnimatedImage;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediatR;

namespace MediaFileClassifier.Ui.Browser.Previews;

/// <summary>
/// Plays an animated GIF or WebP from its file, from the first frame at its own speed (E14-S09). One that would take
/// more than <see cref="MaxBytes"/> decoded stays still.
/// </summary>
/// <param name="sender">Reads where the item's file is.</param>
/// <param name="previews">Loads the animation.</param>
public sealed class AnimatedImagePreviewSource(ISender sender, PreviewLoader previews) : IHoverPreviewSource
{
    /// <summary>
    /// The most memory a hovered animation may take once every frame is decoded, 64 MB.
    /// </summary>
    public const long MaxBytes = 64L * 1024 * 1024;

    /// <inheritdoc />
    public bool CanPreview(MediaItemSummary item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item is { MediaType: MediaType.AnimatedImage, IsFolderOffline: false };
    }

    /// <inheritdoc />
    public async Task<IHoverPreview?> LoadAsync(MediaItemSummary item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (await sender.Send(new GetItemDetailsQuery(item.Id), cancellationToken) is not { } details)
        {
            return null;
        }

        // The header is read and decoded off the UI thread.
        var load = await Task.Run(() => previews.LoadAnimationAsync(details, MaxBytes, cancellationToken), cancellationToken);
        return load?.Animation is { } animation ? new Playback(animation) : null;
    }

    private sealed class Playback : IHoverPreview
    {
        private readonly IAnimatedBitmap animation;
        private readonly AnimatedImage image;

        public Playback(IAnimatedBitmap animation)
        {
            this.animation = animation;
            image = new AnimatedImage { Source = animation, Stretch = Stretch.Uniform, IsPlaying = true };
            var background = new Border { Child = image };
            background[!Border.BackgroundProperty] = new DynamicResourceExtension("Brush.Surface.Tile");
            View = background;
        }

        public Control View { get; }

        public void Dispose()
        {
            image.IsPlaying = false;
            image.Source = null!;
            (animation as IDisposable)?.Dispose();
        }
    }
}
