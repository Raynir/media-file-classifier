using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views.Guide;

/// <summary>The guide's window.</summary>
public partial class GuideWindow : Window
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GuideWindow"/> class.
    /// </summary>
    public GuideWindow()
    {
        InitializeComponent();
        Activated += (_, _) => View.RefreshCommands();
    }
}
