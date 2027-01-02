using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Guide;
using MediaFileClassifier.Ui.ViewModels.Guide;

namespace MediaFileClassifier.Ui.Views.Guide;

/// <summary>
/// Builds the controls of one topic (D1507 to D1511). Text can be selected across the buttons in a line; copying puts
/// their labels where they stand.
/// </summary>
public sealed class GuideTopicView : StackPanel
{
    // Avalonia puts this character into a text block's text where a control stands.
    private const char ControlMark = '\uFFFC';

    // Where the words of a control in a line stand, from its top, for 14 px text.
    private const double ButtonHeight = 22;
    private const double ButtonBaseline = 17.5;
    private const double KeyBaseline = 14;
    private const double LinkBaseline = 17;

    private readonly Dictionary<string, Control> anchors = new(StringComparer.Ordinal);
    private readonly List<(AppCommand Command, PropertyChangedEventHandler Handler)> watched = [];
    private readonly List<Action> refreshers = [];
    private GuideViewModel model = null!;
    private Control? title;

    /// <summary>
    /// Initializes a new instance of the <see cref="GuideTopicView"/> class.
    /// </summary>
    public GuideTopicView()
    {
        Spacing = 12;
    }

    /// <summary>Gets or sets what shows a picture at full size.</summary>
    public Action<Bitmap, string>? PictureOpened { get; set; }

    /// <summary>
    /// The text a selection copies: every control in it is replaced by its label.
    /// </summary>
    /// <param name="selected">The selected text.</param>
    /// <param name="controlsBefore">How many controls stand before the selection.</param>
    /// <param name="labels">The labels of the block's controls, in order.</param>
    /// <returns>The readable text.</returns>
    public static string Readable(string selected, int controlsBefore, IReadOnlyList<string> labels)
    {
        var text = new System.Text.StringBuilder(selected.Length);
        var next = controlsBefore;
        foreach (var c in selected)
        {
            if (c != ControlMark)
            {
                text.Append(c);
            }
            else if (next < labels.Count)
            {
                text.Append(labels[next++]);
            }
        }

        return text.ToString();
    }

    /// <summary>Builds the model's topic.</summary>
    /// <param name="viewModel">The guide.</param>
    public void Show(GuideViewModel viewModel)
    {
        Detach();
        model = viewModel;
        if (viewModel.Page is not { } page)
        {
            return;
        }

        if (page.IsUntranslated)
        {
            Children.Add(Note(viewModel.Localizer.Get("Guide_NotTranslated")));
        }

        title = Text([new GuideRun(page.Title)], "GuideTitle");
        title.Focusable = true;
        AutomationProperties.SetHeadingLevel(title, 1);
        Children.Add(title);
        if (page.Summary.Length > 0)
        {
            Children.Add(Text([new GuideRun(page.Summary)], "GuideText"));
        }

        var headings = page.Blocks.OfType<GuideHeading>().Where(heading => heading.Anchor is not null).ToList();
        if (headings.Count >= 3)
        {
            Children.Add(Contents(headings));
        }

        foreach (var block in page.Blocks)
        {
            Children.Add(block switch
            {
                GuideHeading heading => Heading(heading),
                GuideList list => List(list),
                GuidePicture picture => Picture(page.Id, picture),
                GuideParagraph paragraph => Text(paragraph.Inlines, "GuideText"),
                _ => throw new InvalidOperationException($"Unknown block {block.GetType().Name}."),
            });
        }

        AddRelated();
    }

    /// <summary>Stops following the commands shown.</summary>
    public void Detach()
    {
        foreach (var (command, handler) in watched)
        {
            command.PropertyChanged -= handler;
        }

        watched.Clear();
        refreshers.Clear();
        anchors.Clear();
        title = null;
        Children.Clear();
    }

    /// <summary>Checks again which commands shown can run.</summary>
    public void RefreshCommands()
    {
        foreach (var command in watched.Select(entry => entry.Command).Distinct().ToList())
        {
            command.Refresh();
        }

        foreach (var refresh in refreshers)
        {
            refresh();
        }
    }

    /// <summary>Finds a heading.</summary>
    /// <param name="anchor">Its anchor.</param>
    /// <returns>The heading's control, or <see langword="null"/>.</returns>
    public Control? FindAnchor(string? anchor) => anchor is null ? null : anchors.GetValueOrDefault(anchor);

    /// <summary>Focuses the topic's title.</summary>
    public void FocusTitle() => title?.Focus();

    private Control Heading(GuideHeading heading)
    {
        var text = Text(heading.Inlines, "GuideHeading");
        text.Margin = new Thickness(0, 12, 0, 0);
        AutomationProperties.SetHeadingLevel(text, 2);
        if (heading.Anchor is { } anchor)
        {
            anchors.TryAdd(anchor, text);
        }

        return text;
    }

    private Control Contents(IReadOnlyList<GuideHeading> headings)
    {
        var links = new StackPanel { Spacing = 4 };
        var label = new TextBlock { Text = model.Localizer.Get("Guide_InThisTopic"), Classes = { "Label" } };
        links.Children.Add(label);
        foreach (var heading in headings)
        {
            var anchor = heading.Anchor!;
            var text = GuideSearch.PlainText(heading.Inlines, Label);
            var link = Link(text);
            link.Click += (_, _) => model.Open(model.Page!.Id, anchor);
            links.Children.Add(link);
        }

        return new Border
        {
            Name = "ContentsBox",
            Child = links,
            Padding = new Thickness(16, 12),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 280,
            [!Border.BorderBrushProperty] = this.GetResourceObservable("Brush.Border.Divider").ToBinding(),
            [!Border.CornerRadiusProperty] = this.GetResourceObservable("Radius.Control").ToBinding(),
        };
    }

    private Control List(GuideList list)
    {
        var rows = new StackPanel { Spacing = 6 };
        for (var i = 0; i < list.Items.Count; i++)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("28,*") };
            var marker = Text([new GuideRun(list.IsNumbered ? (i + 1).ToString(CultureInfo.CurrentCulture) + "." : "•")], "GuideText");
            marker.HorizontalAlignment = HorizontalAlignment.Right;
            marker.Margin = new Thickness(0, 0, 8, 0);
            var item = Text(list.Items[i], "GuideText");
            Grid.SetColumn(item, 1);
            row.Children.Add(marker);
            row.Children.Add(item);
            rows.Children.Add(row);
        }

        return rows;
    }

    private Control Picture(string topicId, GuidePicture picture)
    {
        var caption = Text([new GuideRun(picture.Caption)], "GuideCaption");
        var culture = model.Localizer.Culture ?? CultureInfo.CurrentUICulture;
        var dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        if (model.Pictures.Load(topicId, picture.Name, dark, culture.TwoLetterISOLanguageName) is not { } bitmap)
        {
            return caption;
        }

        var description = picture.Description.Length > 0 ? picture.Description : picture.Caption;
        var button = new Button
        {
            Content = new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly },
            Padding = default,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(button, description);
        button.Click += (_, _) => PictureOpened?.Invoke(bitmap, description);
        return new StackPanel { Spacing = 4, Children = { button, caption } };
    }

    private Control Note(string message)
    {
        var icon = new PathIcon { Width = 14, Height = 14 };
        icon.Bind(PathIcon.DataProperty, this.GetResourceObservable("Icon.Info"));
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        var row = new DockPanel { Children = { icon, text } };
        icon.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        return new Border
        {
            Name = "NotTranslatedNote",
            Child = row,
            Padding = new Thickness(12, 8),
            [!Border.BackgroundProperty] = this.GetResourceObservable("Brush.Surface.Panel").ToBinding(),
            [!Border.CornerRadiusProperty] = this.GetResourceObservable("Radius.Control").ToBinding(),
        };
    }

    private void AddRelated()
    {
        var related = model.Related;
        if (related.Count > 0)
        {
            var links = new StackPanel { Spacing = 4, Margin = new Thickness(0, 16, 0, 0), Name = "RelatedTopics" };
            var label = new TextBlock { Text = model.Localizer.Get("Guide_Related"), Classes = { "Label" } };
            AutomationProperties.SetHeadingLevel(label, 2);
            links.Children.Add(label);
            foreach (var topic in related)
            {
                var link = Link(topic.Title);
                link.Click += (_, _) => model.Open(topic.TopicId);
                links.Children.Add(link);
            }

            Children.Add(links);
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0), ItemSpacing = 8, LineSpacing = 8 };
        AddNeighbour(buttons, model.Previous, "PreviousTopic", "Guide_Previous", "Icon.ChevronLeft", iconFirst: true);
        AddNeighbour(buttons, model.Next, "NextTopic", "Guide_Next", "Icon.ChevronRight", iconFirst: false);
        if (buttons.Children.Count > 0)
        {
            Children.Add(buttons);
        }
    }

    private void AddNeighbour(Panel panel, GuideTopicReference? topic, string name, string hintKey, string iconKey, bool iconFirst)
    {
        if (topic is null)
        {
            return;
        }

        var icon = new PathIcon { Width = 10, Height = 10 };
        icon.Bind(PathIcon.DataProperty, this.GetResourceObservable(iconKey));
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(new TextBlock { Text = topic.Title, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Insert(iconFirst ? 0 : 1, icon);
        var button = new Button { Name = name, Content = content };
        AutomationProperties.SetName(button, model.Localizer.Get(hintKey) + ": " + topic.Title);
        ToolTip.SetTip(button, model.Localizer.Get(hintKey));
        button.Click += (_, _) => model.Open(topic.TopicId);
        panel.Children.Add(button);
    }

    private SelectableTextBlock Text(IReadOnlyList<GuideInline> pieces, string style)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Classes = { style } };
        var labels = new List<string>();

        void Embed(Control control, string label)
        {
            labels.Add(label);
            text.Inlines!.Add(new InlineUIContainer(control) { BaselineAlignment = BaselineAlignment.Baseline });
        }

        foreach (var piece in pieces)
        {
            switch (piece)
            {
                case GuideRun run:
                    AddRuns(text.Inlines!, run.Text, run.Bold);
                    break;
                case GuideCommandButton button when model.Commands.TryGet(button.CommandId, out var command):
                    if (!command.IsOnThisPlatform)
                    {
                        AddRuns(text.Inlines!, command.PlainLabel, bold: false);
                        break;
                    }

                    Embed(CommandButton(command), command.PlainLabel);
                    if (command.GestureText is not null)
                    {
                        text.Inlines!.Add(new Run(" "));
                    }

                    // Added even without a key, so that it appears as soon as the command gets one.
                    Embed(KeyTag(command), command.GestureText ?? string.Empty);
                    break;
                case GuideKeyTag tag when model.Commands.TryGet(tag.CommandId, out var command):
                    Embed(KeyTag(command), command.GestureText ?? string.Empty);
                    break;
                case GuideCommandButton button:
                    AddRuns(text.Inlines!, button.Markup, bold: false);
                    break;
                case GuideKeyTag tag:
                    AddRuns(text.Inlines!, tag.Markup, bold: false);
                    break;
                case GuideTopicLink link when model.IsListed(link.TopicId):
                    var topicLink = Link(link.Text);
                    topicLink.Click += (_, _) => model.Open(link.TopicId, link.Anchor);
                    TextBlock.SetBaselineOffset(topicLink, LinkBaseline);
                    Embed(topicLink, link.Text);
                    break;
                case GuideTopicLink link:
                    AddRuns(text.Inlines!, link.Text, bold: false);
                    break;
                case GuideSettingsLink link when SettingCategories.All.FirstOrDefault(
                    category => string.Equals(category, link.Page, StringComparison.OrdinalIgnoreCase)) is { } category:
                    Embed(SettingsLink(link.Text, category), link.Text);
                    break;
                case GuideSettingsLink link:
                    AddRuns(text.Inlines!, link.Text, bold: false);
                    break;
            }
        }

        text.CopyingToClipboard += (_, e) => Copy(text, labels, e);
        return text;
    }

    private static void Copy(SelectableTextBlock text, IReadOnlyList<string> labels, RoutedEventArgs e)
    {
        var all = text.Inlines?.Text ?? string.Empty;
        var start = Math.Clamp(Math.Min(text.SelectionStart, text.SelectionEnd), 0, all.Length);
        var selected = text.SelectedText;
        if (selected.Length == 0 || TopLevel.GetTopLevel(text)?.Clipboard is not { } clipboard)
        {
            return;
        }

        e.Handled = true;
        _ = clipboard.SetTextAsync(Readable(selected, all.AsSpan(0, start).Count(ControlMark), labels));
    }

    private void AddRuns(InlineCollection inlines, string text, bool bold)
    {
        foreach (var (part, marked) in Split(text, model.Terms))
        {
            var run = new Run(part);
            if (bold)
            {
                run.FontWeight = FontWeight.SemiBold;
            }

            if (marked)
            {
                run.Bind(TextElement.BackgroundProperty, this.GetResourceObservable("Brush.Highlight.Match"));
            }

            inlines.Add(run);
        }
    }

    // The words of the search, marked until the search is cleared.
    private static IEnumerable<(string Part, bool Marked)> Split(string text, IReadOnlyList<string> words)
    {
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        var start = 0;
        while (start < text.Length)
        {
            var at = -1;
            var length = 0;
            foreach (var word in words)
            {
                var index = compare.IndexOf(text.AsSpan(start), word, CompareOptions.IgnoreCase, out var matched);
                if (index >= 0 && matched > 0 && (at < 0 || start + index < at || (start + index == at && matched > length)))
                {
                    at = start + index;
                    length = matched;
                }
            }

            if (at < 0)
            {
                yield return (text[start..], false);
                yield break;
            }

            if (at > start)
            {
                yield return (text[start..at], false);
            }

            yield return (text.Substring(at, length), true);
            start = at + length;
        }
    }

    private Button CommandButton(AppCommand command)
    {
        var label = new TextBlock { Classes = { "GuideText" } };
        var button = new Button
        {
            Classes = { "GuideCommand" },
            Content = label,
            Padding = new Thickness(10, 0),
            Height = ButtonHeight,
            MinHeight = 0,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        TextBlock.SetBaselineOffset(button, ButtonBaseline);
        ToolTip.SetShowOnDisabled(button, true);
        button.Click += (_, _) => model.Host.Run(command);
        Follow(command, () =>
        {
            var reason = model.Host.IsDialogOpen ? model.Localizer.Get("Guide_DialogOpen") : command.DisabledReason;
            label.Text = command.PlainLabel;
            button.IsEnabled = reason is null;
            ToolTip.SetTip(button, reason);
            AutomationProperties.SetName(button, reason is null ? command.PlainLabel : $"{command.PlainLabel}. {reason}");
        });
        return button;
    }

    private Border KeyTag(AppCommand command)
    {
        var key = new TextBlock();
        key.VerticalAlignment = VerticalAlignment.Center;
        var tag = new Border
        {
            Child = key,
            Height = ButtonHeight - 2,
            Padding = new Thickness(6, 0),
            BorderThickness = new Thickness(1),
            [!Border.BorderBrushProperty] = this.GetResourceObservable("Brush.Border.Control").ToBinding(),
            [!Border.CornerRadiusProperty] = this.GetResourceObservable("Radius.Control").ToBinding(),
        };
        tag.Classes.Add("GuideKey");
        TextBlock.SetBaselineOffset(tag, KeyBaseline);
        Follow(command, () =>
        {
            key.Text = command.GestureText;
            tag.IsVisible = command.GestureText is not null;
            AutomationProperties.SetName(
                key,
                command.GestureText is null ? string.Empty : model.Localizer.Format("Guide_Shortcut", command.GestureText));
        });
        return tag;
    }

    private HyperlinkButton SettingsLink(string text, string category)
    {
        var link = Link(text);
        ToolTip.SetShowOnDisabled(link, true);
        link.Click += (_, _) => model.Host.OpenSettings(category);
        TextBlock.SetBaselineOffset(link, LinkBaseline);

        // Settings can't change behind a dialog that uses them.
        void Refresh()
        {
            var reason = model.Host.IsDialogOpen ? model.Localizer.Get("Guide_DialogOpen") : null;
            link.IsEnabled = reason is null;
            ToolTip.SetTip(link, reason);
        }

        Refresh();
        refreshers.Add(Refresh);
        return link;
    }

    private static HyperlinkButton Link(string text) => new()
    {
        Classes = { "GuideLink" },
        Content = new TextBlock { Text = text, TextDecorations = TextDecorations.Underline, Classes = { "GuideText" }, TextWrapping = TextWrapping.Wrap },
        Padding = default,
        MinHeight = 0,
    };

    private void Follow(AppCommand command, Action update)
    {
        PropertyChangedEventHandler handler = (_, _) => update();
        command.PropertyChanged += handler;
        watched.Add((command, handler));
        refreshers.Add(update);
        command.Refresh();
        update();
    }

    private string? Label(string commandId) => model.Commands.TryGet(commandId, out var command) ? command.PlainLabel : null;
}
