using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace MediaFileClassifier.Ui.Views.Search;

/// <summary>
/// The sort dropdown and direction button above the results (E10-S04-T02).
/// </summary>
public partial class SortBarView : UserControl
{
    /// <summary>
    /// The border of a row in the list: a line above the first custom field, none for the others.
    /// </summary>
    public static readonly IValueConverter DividerAbove = new FuncValueConverter<bool, Thickness>(hasDivider => hasDivider ? new Thickness(0, 1, 0, 0) : default);

    /// <summary>
    /// Initializes a new instance of the <see cref="SortBarView"/> class.
    /// </summary>
    public SortBarView() => InitializeComponent();
}
