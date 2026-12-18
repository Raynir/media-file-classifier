using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// The "Download FFmpeg ↗" link (MFC-1170): opens the official FFmpeg page in the user's browser. The app downloads
/// nothing itself (D827). One control for the wizard, Settings, the Transcript tab and the notices that name FFmpeg.
/// </summary>
public partial class FfmpegDownloadLink : HyperlinkButton
{
    /// <summary>
    /// The page the link opens: FFmpeg's own download page, at its Windows builds.
    /// </summary>
    public static readonly Uri DownloadPage = new("https://ffmpeg.org/download.html#build-windows");

    /// <summary>
    /// Initializes a new instance of the <see cref="FfmpegDownloadLink"/> class.
    /// </summary>
    public FfmpegDownloadLink()
    {
        InitializeComponent();
        NavigateUri = DownloadPage;
    }
}
