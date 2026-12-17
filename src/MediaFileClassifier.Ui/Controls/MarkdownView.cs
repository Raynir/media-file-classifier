using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// Shows <see cref="Markdown"/> as read-only text (E19-S05-T01: the release notes): headings, paragraphs, lists, code
/// and links, which open in the browser. See <see cref="MarkdownDocument"/> for what it understands.
/// </summary>
public sealed class MarkdownView : StackPanel
{
    /// <summary>Defines the <see cref="Markdown"/> property.</summary>
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    private const double IndentPerLevel = 16;

    /// <summary>
    /// Initializes a new instance of the <see cref="MarkdownView"/> class.
    /// </summary>
    public MarkdownView()
    {
        Spacing = 6;
    }

    /// <summary>
    /// Gets or sets the Markdown to show.
    /// </summary>
    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty)
        {
            Build();
        }
    }

    private static TextBlock Text(MarkdownBlock block)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        foreach (var span in block.Spans)
        {
            text.Inlines!.Add(Inline(span, text));
        }

        return text;
    }

    private static Inline Inline(MarkdownSpan span, TextBlock owner)
    {
        if (span.Link is { } link)
        {
            var button = new HyperlinkButton
            {
                Content = span.Text,
                NavigateUri = link,
                Padding = default,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            ToolTip.SetTip(button, link.ToString());
            button.Bind(Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty, owner.GetObservable(TextBlock.FontSizeProperty));
            return new InlineUIContainer(button) { BaselineAlignment = BaselineAlignment.TextBottom };
        }

        var run = new Run(span.Text);
        if (span.Bold)
        {
            run.FontWeight = FontWeight.SemiBold;
        }

        if (span.Italic)
        {
            run.FontStyle = FontStyle.Italic;
        }

        if (span.Code && Application.Current?.TryGetResource("Font.Family.Mono", null, out var mono) == true && mono is FontFamily family)
        {
            run.FontFamily = family;
        }

        return run;
    }

    private void Build()
    {
        Children.Clear();
        foreach (var block in MarkdownDocument.Parse(Markdown))
        {
            Children.Add(block.Kind switch
            {
                MarkdownBlockKind.Heading => Heading(block),
                MarkdownBlockKind.ListItem => ListItem(block),
                MarkdownBlockKind.Code => Code(block),
                _ => Text(block),
            });
        }
    }

    private static Control Heading(MarkdownBlock block)
    {
        var text = Text(block);
        text.FontWeight = FontWeight.SemiBold;
        text.Margin = new Thickness(0, 4, 0, 0);
        if (block.Level <= 2)
        {
            text.Classes.Add("Title");
        }

        return text;
    }

    private static Control ListItem(MarkdownBlock block)
    {
        var marker = new TextBlock
        {
            Text = block.Marker ?? "•",
            Margin = new Thickness(0, 0, 6, 0),
        };
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(marker, Avalonia.Automation.AccessibilityView.Raw);
        var text = Text(block);
        DockPanel.SetDock(marker, Dock.Left);
        return new DockPanel
        {
            Margin = new Thickness(block.Level * IndentPerLevel, 0, 0, 0),
            Children = { marker, text },
        };
    }

    private static Control Code(MarkdownBlock block)
    {
        var text = Text(block);
        text.TextWrapping = TextWrapping.NoWrap;
        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = text,
        };
    }
}
