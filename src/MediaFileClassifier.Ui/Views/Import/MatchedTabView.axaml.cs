using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>The Matched tab of the Report page.</summary>
public partial class MatchedTabView : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="MatchedTabView"/> class.</summary>
    public MatchedTabView()
    {
        InitializeComponent();
        ReportRowKeys.Attach(List);
        ReportListPlace.Attach(this, List);
    }
}
