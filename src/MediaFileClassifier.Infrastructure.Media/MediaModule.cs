using MediaFileClassifier.Infrastructure.Abstractions.Audio;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Errors;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Abstractions.Previews;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.Infrastructure.Abstractions.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Audio;
using MediaFileClassifier.Infrastructure.Media.Formats;
using MediaFileClassifier.Infrastructure.Media.Frames;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Sidecars;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaFileClassifier.Infrastructure.Media;

/// <summary>
/// Registers the media format handling (E03).
/// </summary>
public static class MediaModule
{
    /// <summary>
    /// Adds the format registry, a handler for each MVP format (D010) and the metadata extractors, the thumbnail generators and the thumbnail cache. A new format is
    /// another <see cref="IMediaFormatHandler"/> registration here. Video metadata, thumbnails and frame sampling need the capability service of
    /// <c>AddInfrastructure</c>, and frame sampling its perceptual hasher. Audio extraction (E06-S09) uses the same FFmpeg.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddMedia(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ImageMetadataExtractor>();
        services.TryAddSingleton(provider => new FfprobeLocator(FfprobeLocator.GetDefaultSearchDirectories(provider.GetService<IAppPaths>()?.FfmpegDirectory)));
        services.TryAddSingleton<VideoMetadataExtractor>();
        services.TryAddSingleton<ImageThumbnailer>();
        services.TryAddSingleton<AnimatedImageThumbnailer>();
        services.TryAddSingleton<VideoThumbnailer>();
        services.TryAddSingleton<IThumbnailCache, ThumbnailCache>();
        services.TryAddSingleton<IKeyframeThumbnails, KeyframeThumbnails>();
        services.TryAddSingleton<ICollectionCoverStore, CollectionCoverStore>();
        services.TryAddSingleton<ISearchImageCopier, SearchImageCopier>();
        services.TryAddSingleton<Abstractions.Search.ISearchImageStore, SearchImageStore>();
        services.TryAddSingleton<IPreviewDecoder, SkiaPreviewDecoder>();
        services.TryAddSingleton<IFrameSampler, FrameSampler>();
        services.TryAddSingleton<IAudioExtractor, FfmpegAudioExtractor>();
        services.TryAddSingleton<ISidecarLocator, SidecarLocator>();
        services.TryAddSingleton<ISidecarWriter, XmpSidecarWriter>();
        services.TryAddSingleton<ISidecarReader, XmpSidecarReader>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, JpegFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, PngFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, WebPFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, GifFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, TiffFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, RawFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, BmpFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, HeicFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, AvifFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, Mp4FormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, MovFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, MkvFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, WebMFormatHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaFormatHandler, AviFormatHandler>());

        // Before TIFF, whose signature most RAW files share.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IImageFormatDecoder, RawImageDecoder>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IImageFormatDecoder, TiffImageDecoder>());

        // The platform's head registers its codec first (D1030).
        services.TryAddSingleton<IPlatformImageCodec, NoPlatformImageCodec>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IImageFormatDecoder, HeicImageDecoder>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IImageFormatDecoder, AvifImageDecoder>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICapabilityContributor, ImageFormatCapabilityContributor>());
        services.TryAddSingleton<IImageConverter, ImageConverter>();
        services.TryAddSingleton<IMediaFormatRegistry, MediaFormatRegistry>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionClassifier, MediaExceptionClassifier>());
        return services;
    }
}
