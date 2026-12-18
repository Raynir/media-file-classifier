using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using MediaFileClassifier.Ui.ViewModels.Browser;

namespace MediaFileClassifier.Ui.Views.Browser;

/// <summary>
/// The match badges at the bottom-left of a result tile, or after the file name in a list row (E09-S06-T01, D884).
/// Browsing shows none, so the strip builds nothing then. The badges are decorative for screen readers.
/// </summary>
public sealed class MatchBadgeStrip : StackPanel
{
    /// <summary>
    /// Defines the <see cref="Badges"/> property.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyList<MatchBadge>?> BadgesProperty =
        AvaloniaProperty.Register<MatchBadgeStrip, IReadOnlyList<MatchBadge>?>(nameof(Badges));

    static MatchBadgeStrip()
    {
        BadgesProperty.Changed.AddClassHandler<MatchBadgeStrip>((strip, _) => strip.Update());
    }

    /// <summary>
    /// Gets or sets the badges to show.
    /// </summary>
    public IReadOnlyList<MatchBadge>? Badges
    {
        get => GetValue(BadgesProperty);
        set => SetValue(BadgesProperty, value);
    }

    private void Update()
    {
        var badges = Badges ?? [];
        if (badges.Count == 0 && Children.Count == 0)
        {
            return;
        }

        Children.Clear();
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        foreach (var badge in badges)
        {
            Control content = badge.Text is { } text
                ? new TextBlock { Text = text }
                : new Avalonia.Controls.Shapes.Path { Data = badge.Icon };
            var border = new Border { Child = content };
            border.Classes.Add("MatchBadge");
            ToolTip.SetTip(border, badge.ToolTip);
            Children.Add(border);
        }
    }
}
