using System.Globalization;

namespace MediaFileClassifier.Evaluation.Commands;

/// <summary>
/// One image of a text check measurement.
/// </summary>
/// <param name="Found">The detector found text.</param>
/// <param name="Read">The OCR engine read text.</param>
/// <param name="CheckTime">Time of the detector.</param>
/// <param name="ReadTime">Time of the OCR engine.</param>
internal sealed record TextCheckSample(bool Found, bool Read, TimeSpan CheckTime, TimeSpan ReadTime);

/// <summary>
/// The time per image with the text check off and on, and what the check costs in missed text.
/// </summary>
/// <param name="Images">Images measured.</param>
/// <param name="Skipped">Images the check skips.</param>
/// <param name="Missed">Skipped images the OCR engine reads text in.</param>
/// <param name="OffMilliseconds">Mean time per image without the check.</param>
/// <param name="OnMilliseconds">Mean time per image with the check.</param>
internal sealed record TextCheckSummary(int Images, int Skipped, int Missed, double OffMilliseconds, double OnMilliseconds)
{
    public static TextCheckSummary From(IReadOnlyList<TextCheckSample> samples) => samples.Count == 0
        ? new TextCheckSummary(0, 0, 0, 0, 0)
        : new TextCheckSummary(
            samples.Count,
            samples.Count(sample => !sample.Found),
            samples.Count(sample => !sample.Found && sample.Read),
            samples.Average(sample => sample.ReadTime.TotalMilliseconds),
            samples.Average(sample => sample.CheckTime.TotalMilliseconds + (sample.Found ? sample.ReadTime.TotalMilliseconds : 0)));

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"{Images} images, {Skipped} skipped, {Missed} of them with text; {OffMilliseconds:0} ms per image without the check, {OnMilliseconds:0} ms with it");
}
