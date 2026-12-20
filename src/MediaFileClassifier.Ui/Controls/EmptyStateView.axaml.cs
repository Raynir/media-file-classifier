using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// The page a tab or panel shows instead of its content (E06-S09 states 2.2–2.6): an icon, a title, a body text and,
/// as the content, the buttons or links that lead out of the state. Every part but the content is optional and takes
/// no room when empty. The icon is decorative; the title and body are the accessible text.
/// </summary>
public partial class EmptyStateView : ContentControl
{
    /// <summary>Defines the <see cref="Icon"/> property.</summary>
    public static readonly StyledProperty<Geometry?> IconProperty =
        AvaloniaProperty.Register<EmptyStateView, Geometry?>(nameof(Icon));

    /// <summary>Defines the <see cref="Title"/> property.</summary>
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<EmptyStateView, string?>(nameof(Title));

    /// <summary>Defines the <see cref="Body"/> property.</summary>
    public static readonly StyledProperty<string?> BodyProperty =
        AvaloniaProperty.Register<EmptyStateView, string?>(nameof(Body));

    /// <summary>
    /// Initializes a new instance of the <see cref="EmptyStateView"/> class.
    /// </summary>
    public EmptyStateView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Gets or sets the icon, one of the <c>Icon.*</c> geometries.
    /// </summary>
    public Geometry? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>
    /// Gets or sets the title.
    /// </summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>
    /// Gets or sets the body text.
    /// </summary>
    public string? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }
}
