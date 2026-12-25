# Thumbnails

How the app makes and stores thumbnails (E03-S04). The thumbnail generators live in `Infrastructure.Media` (D097), and each format handler owns one (D098).

## Format and sizes

- **Two sizes:** 256 and 512 pixels on the longest edge, so a grid cell stays sharp at every size on high-DPI screens. Smaller images are never upscaled.
- **WebP at quality 80**, encoded with SkiaSharp. Avalonia already ships SkiaSharp on Windows and Android, so this adds no native library. WebP keeps transparency.
- **Resampling:** large reductions halve with a 2×2 box filter, then take the last step with a Mitchell cubic, so they don't alias. JPEGs decode at a reduced size (1/2, 1/4 or 1/8) when that still gives at least 512 pixels.

Measured on a desktop CPU, one thread, both sizes per item:

| Source | Time | 256 | 512 |
|--------|------|-----|-----|
| 12 MP JPEG | 46 ms | 5.5 KB | 14.4 KB |
| 24 MP JPEG | 37 ms | 1.8 KB | 5.0 KB |
| 640×480 photo-like JPEG (`jpeg-exif.jpg`) | 33 ms | 9.7 KB | 50.7 KB |
| 320×240 WebP | 14 ms | 13.3 KB | 20.5 KB |
| 1080p video, 30 s | 159 ms | 2.8 KB | 6.8 KB |
| 4K video, 60 s | 401 ms | 2.4 KB | 6.5 KB |

Video time is mostly starting FFmpeg, once per position tried.

## Orientation

- **Photos:** the EXIF orientation from the item's metadata (E03-S03) turns the pixels upright before scaling. The decoder leaves the pixels as stored.
- **Videos:** FFmpeg applies the display rotation itself when it reads a frame (D106), so the thumbnailer doesn't rotate again.

## Representative frames

- **Animated GIF and WebP:** the first frame that isn't one flat colour within the first 10 frames, so an empty first frame doesn't become the thumbnail. If all ten are flat, the first frame.
- **Video:** the frame at 10% of the duration, past most intros. If it's blank (mean luma below 16 of 255, or one flat colour), the thumbnailer tries 25% and 50%, then the first frame. If every frame it tries is blank, it keeps the brightest. A video of unknown duration tries the first frame only.
- **Without FFmpeg** (D068), a video gets no thumbnail and the warning `ThumbnailFfmpegUnavailable`. That's never a failure: the item is registered and shows a placeholder. Regenerating after FFmpeg is installed makes the thumbnail.

## Cache

`IThumbnailCache` keeps the files at `<name>.mfc/thumbnails/<xx>/<item-id>-256.webp` and `-512.webp`, where `xx` is the last two hex digits of the item ID (D078, `LibraryLayout.GetThumbnailPath`). The files are the only state: there's no database column.

- **Lookup:** `Find` builds the path from the item ID and checks the file, so it takes constant time. A thumbnail written before the item's file last changed is stale, and `Find` returns `null`. New thumbnails are stamped with the current time or the file's modification time, whichever is later, so a file time in the future doesn't keep them stale.
- **Generation:** `GenerateAsync` runs the item's format handler's generator on the thread pool, at most half the cores at a time, until the job system (E05) schedules the work. It writes through a temporary file, so a reader never sees half a thumbnail, and replaces any old ones.
- **Failure:** a file that can't be decoded gives no thumbnail and the warning `ThumbnailFailed` with the error. The old thumbnails are deleted. The import pipeline (E03-S07) stores the warnings with the item's technical metadata warnings.
- **Invalidation:** `Invalidate` deletes an item's thumbnails, when its file changes (E02-S04-T03) or the item is removed. Regenerating (E02-S06-T02) is another `GenerateAsync`.

## Keyframe pictures

The preview's keyframe strip (E14-S13, D227) shows a picture for each keyframe of a video or animated image. Analysis writes them from the frames it has already decoded (`IKeyframeThumbnails.StoreAsync`, called from `ItemKeyframeSampler`, which samples and stores an item's keyframes for both `AnalysisInputs` and `ItemEmbeddingAnalyzer`; the Debug-only smoke runner seeds its own), as WebP at quality 80 with a longest edge of 192 pixels, next to the item's thumbnails: `thumbnails/<xx>/<item-id>-frame-<index>.webp` (`LibraryLayout.GetKeyframeThumbnailPath`). There is no database column. Keyframe IDs change each time an item is sampled again, so the file is named by item and index; a new analysis deletes the item's old pictures first. `IThumbnailCache.Invalidate` deletes them with the thumbnails. A file-system failure is logged and leaves the strip without pictures. Items analysed before this show the keyframes' times only until they're analysed again.

## Placeholders

`MediaThumbnail` in `Ui/Controls` is the thumbnail cell. It shows the thumbnail when there is one. Otherwise it shows a placeholder: the media type's icon (image, animated image or video) on a tile, with an error badge when generation failed. The placeholder is drawn rather than stored, so it follows the theme and stays sharp at any grid size, and the media browser never shows an empty cell. The look is provisional until the media browser design (E14).

## Formats SkiaSharp can't read

`IImageConverter` (E03-S08) is the one place that knows them. Everything that decodes a picture file (thumbnails, preview, perceptual hash, AI analysis, image search and collection covers) passes it through the converter first. JPEG, PNG, GIF, WebP and BMP come back untouched. A TIFF becomes an in-memory 32-bit sRGB BMP of its first page.

To add a format, implement `IImageFormatDecoder` and register it in `AddMedia`, with its `IMediaFormatHandler`. Its `UnavailableReason` says why it can't be decoded on this device, and `ImageFormatCapabilityContributor` reports that as a capability flag.

`TiffImageDecoder` uses LibTiff.NET, which is managed code. It checks the sizes a file claims before reserving memory, refuses pages over 200 megapixels, and converts pages over 50 megapixels one at a time: a 200-megapixel page took up to 2.9 GB at its peak.

### RAW

A RAW file is shown by the largest JPEG the camera embedded in it (D1031); the sensor data isn't developed. CR2, CR3, NEF, ARW, DNG and RAF are one format, `raw`.

- **Finding the JPEG:** `RawFile` reads its place from the file's own structure: TIFF directories, the boxes of a CR3, or Fujifilm's header. All offsets, sizes and counts are untrusted, so whatever lies outside the file counts as missing.
- **Telling RAW from TIFF:** most RAW files start like any TIFF. `RawImageDecoder.MatchesContent` looks for sensor data, a DNG version or a Canon or Sony mark, and is registered before `TiffImageDecoder`. A plain TIFF with a RAW extension is still decoded as TIFF.
- **Smallest preview:** 512 pixels on the longest edge, the size of a large thumbnail. A file with only smaller ones is imported with metadata and a placeholder.
- **DNG without a usable preview:** SkiaSharp renders it, up to 100 megapixels and one at a time above 50. It took 168 MB and 0.5 s for 12 megapixels, 958 MB and 3 s for 101. It isn't tested on Android.
- **Dimensions** are those of the camera's picture, not of the preview: a Sony A7M3 has 6000 x 4000 with a preview of 1616 x 1080.
- **Orientation** is the container's. The decoder drops the preview's own EXIF, and for `upright` adds one with that orientation, so the JPEG isn't encoded again.
- **Damaged files:** about 320,000 randomly damaged files, 70,000 of them DNGs for the renderer (2026-12-24), never crashed the process and took at most 2.6 s and 1.2 GB. Errors become `InvalidDataException`. The renderer gets a copy in memory: it seeks to impossible positions, and an exception from a .NET stream would pass through native code.

### HEIC and AVIF

The operating system decodes these (D1030), so the app ships no HEVC decoder. `HeicImageDecoder` and `AvifImageDecoder` are shared code: they check the limits (200 and 100 megapixels) and build the BMP. The pixels come from `IPlatformImageCodec`, which each head registers before `AddMedia`: `WindowsImageCodec` in `Desktop` uses the Windows Imaging Component. Android has none yet, so `NoPlatformImageCodec` reports both formats as unavailable there.

- **Telling the formats apart:** `HeifBrands` reads the brands in the `ftyp` box. A general HEIF brand (`mif1`, `msf1`) counts as AVIF when a compatible brand says so, otherwise as HEIC.
- **Orientation:** Windows always turns and crops the picture the way the container says. The EXIF orientation repeats that, so it is ignored and the item's orientation is Normal. `HeifStructure` reads the upright size from the container, so it is known without a codec.
- **Main picture only:** other pictures and image sequences in the file are ignored. A sequence without a still picture can't be decoded.
- **Colors:** Windows converts wide-gamut and 10-bit pictures to 8-bit sRGB, and drops transparency: transparent areas show the color stored under them, often black.
- **Memory on Windows:** HEIC took 0.5 GB for 48 megapixels and 1.3 GB for 200; AVIF took 1.4 GB for 48, hence its lower limit.
- **Damaged files:** WIC is native code in the app's process. About 19,600 randomly damaged files (2026-12-24) gave only errors: no crash, at most 0.2 s and 350 MB. All errors become `InvalidDataException`.

**A missing codec.** Windows lists one HEIF decoder, which says nothing about the HEVC and AV1 extensions, so `WindowsImageCodec` decodes a tiny picture of each format at startup to find out. Without the codec:

1. The converter throws `ImageDecoderUnavailableException`. The file is imported with its metadata and the warning `ThumbnailDecoderUnavailable`, whose detail is the capability's ID.
2. Analysis leaves the item Pending (`DecoderUnavailable`), like a video without FFmpeg.
3. Settings › General › App data names the missing extensions, with links to the Microsoft Store.
4. Once the capability is available, after a restart, `RedoOnDecoderAvailable` sends `RedoPicturesCommand`. Its job redoes the metadata, thumbnail and perceptual hash and hands the item to automatic analysis.
