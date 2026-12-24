using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// A link to a Windows extension's page in the Microsoft Store, opened in the user's browser (E03-S08). The app installs
/// nothing itself.
/// </summary>
public partial class StoreLink : HyperlinkButton
{
    /// <summary>
    /// The <see cref="ExtensionName"/> property.
    /// </summary>
    public static readonly StyledProperty<string?> ExtensionNameProperty = AvaloniaProperty.Register<StoreLink, string?>(nameof(ExtensionName));

    /// <summary>
    /// The <see cref="ProductId"/> property.
    /// </summary>
    public static readonly StyledProperty<string?> ProductIdProperty = AvaloniaProperty.Register<StoreLink, string?>(nameof(ProductId));

    /// <summary>
    /// Initializes a new instance of the <see cref="StoreLink"/> class.
    /// </summary>
    public StoreLink() => InitializeComponent();

    /// <summary>
    /// Gets or sets the extension's name, shown as the link's text.
    /// </summary>
    public string? ExtensionName
    {
        get => GetValue(ExtensionNameProperty);
        set => SetValue(ExtensionNameProperty, value);
    }

    /// <summary>
    /// Gets or sets the extension's Microsoft Store product ID.
    /// </summary>
    public string? ProductId
    {
        get => GetValue(ProductIdProperty);
        set => SetValue(ProductIdProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);
        if (change.Property == ProductIdProperty)
        {
            NavigateUri = ProductId is { } id ? new Uri($"https://apps.microsoft.com/detail/{id}") : null;
        }
    }
}
