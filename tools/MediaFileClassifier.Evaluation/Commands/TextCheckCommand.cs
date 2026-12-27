using System.Diagnostics;
using MediaFileClassifier.Evaluation.Systems;
using MediaFileClassifier.Infrastructure.Abstractions.AI;

namespace MediaFileClassifier.Evaluation.Commands;

/// <summary>
/// Measures the "Skip pictures without text" option (D355, E06-S14-T02) with a vision model: each image is checked by
/// the in-process text detector and read by the model, so the time with and without the check comes from the same calls.
/// </summary>
internal static class TextCheckCommand
{
    public static async Task<int> RunAsync(CommandOptions options, TextWriter output, CancellationToken cancellationToken)
    {
        var data = EvaluateCommand.Load(options);
        var (_, items, candidates) = OcrCommand.SelectItems(data);
        var (detector, detectorName) = OcrCommand.CreateRapidOcr(options);
        using var disposeDetector = detector;
        var (reader, readerName, http) = OcrCommand.CreateVlm(options);
        using var disposeHttp = http;
        using var media = new CorpusMedia();

        // The first call of each loads its model, so it isn't timed. A blank image keeps the server from caching a timed one.
        var pixels = new byte[256 * 256 * 4];
        Array.Fill(pixels, byte.MaxValue);
        var first = AiImage.FromRgba(pixels, 256, 256, "warm-up");
        await detector.HasTextAsync(first, cancellationToken).ConfigureAwait(false);
        await reader.RecognizeTextAsync(first, cancellationToken).ConfigureAwait(false);

        output.WriteLine($"{detectorName} before {readerName}");
        foreach (var (name, group) in new[] { ("ground truth", items), ("no-text candidates", candidates) })
        {
            var samples = new List<TextCheckSample>();
            foreach (var item in group.Where((_, index) => index % options.Every == 0))
            {
                var image = await OcrCommand.LoadImageAsync(media, data, item, cancellationToken).ConfigureAwait(false);
                var started = Stopwatch.GetTimestamp();
                var found = await detector.HasTextAsync(image, cancellationToken).ConfigureAwait(false);
                var check = Stopwatch.GetElapsedTime(started);
                started = Stopwatch.GetTimestamp();
                var read = await reader.RecognizeTextAsync(image, cancellationToken).ConfigureAwait(false);
                samples.Add(new TextCheckSample(found, read.Value.HasText, check, Stopwatch.GetElapsedTime(started)));
                if (!found && read.Value.HasText)
                {
                    output.WriteLine($"    skipped, but the model read {item.Id}: {read.Value.Text.ReplaceLineEndings(" / ")}");
                }
            }

            output.WriteLine($"  {name}: {TextCheckSummary.From(samples)}");
        }

        return 0;
    }
}
