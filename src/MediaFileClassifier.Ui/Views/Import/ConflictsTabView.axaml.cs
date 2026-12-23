using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>The Conflicts tab of the Report page.</summary>
public partial class ConflictsTabView : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="ConflictsTabView"/> class.</summary>
    public ConflictsTabView()
    {
        InitializeComponent();
        ReportListPlace.Attach(this, Cards);
    }
}
