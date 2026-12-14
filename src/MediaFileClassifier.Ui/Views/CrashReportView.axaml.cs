using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views;

/// <summary>
/// The "didn't close properly" card and report viewer (E19-S08-T01), on the shared <see cref="Controls.OverlayCardHost"/>.
/// </summary>
public partial class CrashReportView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CrashReportView"/> class.
    /// </summary>
    public CrashReportView()
    {
        InitializeComponent();
    }
}
