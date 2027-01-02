using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace MediaFileClassifier.Ui.Guide;

/// <summary>The guide's pictures.</summary>
public interface IGuidePictures
{
    /// <summary>Loads a picture for the theme and language shown, or the English one.</summary>
    /// <param name="topicId">The topic.</param>
    /// <param name="name">Name within the topic.</param>
    /// <param name="dark">Whether the window is dark.</param>
    /// <param name="language">Two-letter language name.</param>
    /// <returns>The picture, or <see langword="null"/> when there is no file.</returns>
    Bitmap? Load(string topicId, string name, bool dark, string language);
}

/// <summary>
/// Pictures packed into this assembly as <c>Assets/Guide/{topic}-{name}.{light|dark}.{language}.webp</c> (D1516).
/// </summary>
public sealed class GuidePictures : IGuidePictures
{
    // A topic is rebuilt on every search keystroke and theme change, so each picture is decoded once.
    private readonly Dictionary<Uri, Bitmap> loaded = [];

    /// <summary>The asset paths to try, best first.</summary>
    /// <param name="topicId">The topic.</param>
    /// <param name="name">Name within the topic.</param>
    /// <param name="dark">Whether the window is dark.</param>
    /// <param name="language">Two-letter language name.</param>
    /// <returns>The paths.</returns>
    public static IEnumerable<Uri> Candidates(string topicId, string name, bool dark, string language)
    {
        var theme = dark ? "dark" : "light";
        return new[] { language, "en" }
            .Distinct(StringComparer.Ordinal)
            .Select(candidate => new Uri($"avares://MediaFileClassifier.Ui/Assets/Guide/{topicId}-{name}.{theme}.{candidate}.webp"));
    }

    /// <inheritdoc />
    public Bitmap? Load(string topicId, string name, bool dark, string language)
    {
        if (Candidates(topicId, name, dark, language).FirstOrDefault(candidate => AssetLoader.Exists(candidate)) is not { } uri)
        {
            return null;
        }

        if (!loaded.TryGetValue(uri, out var picture))
        {
            using var stream = AssetLoader.Open(uri);
            loaded[uri] = picture = new Bitmap(stream);
        }

        return picture;
    }
}
