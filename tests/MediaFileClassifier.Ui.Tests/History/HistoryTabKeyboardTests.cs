using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.Views.Details;
using static MediaFileClassifier.Ui.Tests.History.HistoryTestData;

namespace MediaFileClassifier.Ui.Tests.History;

/// <summary>
/// The keyboard, focus, scrolling and accessible names of the History tab and its restore popup (E07-S07, design
/// sections 3, 4, 6 and 7).
/// </summary>
public sealed class HistoryTabKeyboardTests
{
    private static readonly string Long = string.Join(' ', Enumerable.Repeat("a long title about a cat", 12));

    private readonly HistorySender sender = new();

    [Fact]
    public Task Popup_FocusesCancel_TabsInReadingOrder_AndEscGoesBackToItsButton() => TestApp.RunAsync(() =>
    {
        using var shown = Show(Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Title, Long, "new")));
        var restore = shown.Button("RestoreRow");

        var popup = shown.Ask(restore, Long, "new");

        var cancel = popup.FindControl<Button>("Cancel")!;
        Assert.True(cancel.IsFocused);
        Assert.Contains(":focus-visible", cancel.Classes);
        var window = TopLevel.GetTopLevel(popup)!;
        Press(window, PhysicalKey.Tab);
        Assert.True(popup.FindControl<Button>("Confirm")!.IsFocused);
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(popup.FindControl<ScrollViewer>("AfterValue")!.IsFocused);
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(popup.FindControl<ScrollViewer>("NowValue")!.IsFocused);

        Press(window, PhysicalKey.Escape);

        Assert.Null(shown.History.Popup);
        Assert.True(restore.IsFocused);
        Assert.Empty(sender.Restores);
    });

    [Fact]
    public Task Popup_OfSeveralFields_ShowsCancelsFocusRing() => TestApp.RunAsync(() =>
    {
        using var shown = Show(Entry(
            MetadataOperationKind.Edit,
            Field(DescriptiveField.Title, "a", "b"),
            Field(DescriptiveField.Description, "c", "d")));

        var popup = shown.Ask(shown.Button("RestoreAll"), "a", "b", DescriptiveField.Description);

        var cancel = popup.FindControl<Button>("Cancel")!;
        Assert.True(cancel.IsFocused);
        Assert.Contains(":focus-visible", cancel.Classes);
    });

    [Fact]
    public Task AfterARestore_TheNewestEntryHasTheFocus() => TestApp.RunAsync(async () =>
    {
        using var shown = Show(
            Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Title, "a", "b")),
            Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Description, "c", "d")));
        var popup = shown.Ask(shown.Buttons("RestoreRow")[1], "c", "d", DescriptiveField.Description);
        sender.Result = new HistoryRestoreResult(Id<MetadataOperation>.New(), [MetadataKey.Of(DescriptiveField.Description)], 0);
        sender.Entries.Insert(0, Entry(MetadataOperationKind.Restore, Field(DescriptiveField.Description, "d", "c")));

        popup.FindControl<Button>("Confirm")!.Command!.Execute(null);
        await shown.History.Restoring;
        await shown.History.Loading;
        Dispatcher.UIThread.RunJobs();

        var list = shown.View.FindControl<ListBox>("Changes")!;
        Assert.True(((ListBoxItem)list.ContainerFromIndex(0)!).IsKeyboardFocusWithin);
        Assert.Equal(3, shown.History.Changes.Count);
    });

    [Fact]
    public Task ScrollingToTheEnd_ReadsOlderChanges_AndARefreshKeepsThePosition() => TestApp.RunAsync(async () =>
    {
        sender.Next = 1;
        sender.Older.Add(Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Title, "oldest", "old")));
        using var shown = Show([.. Enumerable.Range(0, 20).Select(number =>
            Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Title, $"{number}", $"{number + 1}")))]);
        var viewer = shown.View.FindControl<ListBox>("Changes")!.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.Equal(20, shown.History.Changes.Count);

        viewer.Offset = new(0, viewer.Extent.Height);
        Dispatcher.UIThread.RunJobs();
        await shown.History.Loading;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(21, shown.History.Changes.Count);

        viewer.Offset = new(0, 200);
        Dispatcher.UIThread.RunJobs();
        shown.History.OnChanged(null);
        await shown.History.Loading;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(200, viewer.Offset.Y, 1d);
    });

    [Fact]
    public Task ALongValue_OpensWithEnterAndAClick() => TestApp.RunAsync(() =>
    {
        using var shown = Show(Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Title, Long, "short")));
        var values = shown.View.GetVisualDescendants().OfType<ToggleButton>().Where(toggle => toggle.Classes.Contains("HistoryValue")).ToList();
        Assert.True(values[0].IsTabStop);
        Assert.False(values[1].IsTabStop);
        var text = (TextBlock)values[0].Content!;
        Assert.Equal(2, text.MaxLines);

        values[0].Focus(NavigationMethod.Tab);
        Press(shown.Window, PhysicalKey.Enter);
        Assert.Equal(0, text.MaxLines);

        var centre = values[0].TranslatePoint(new(10, 10), shown.Window)!.Value;
        shown.Window.MouseDown(centre, MouseButton.Left);
        shown.Window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, text.MaxLines);
    });

    [Fact]
    public Task Names_SayTheChangeItsValuesAndItsButtons() => TestApp.RunAsync(() =>
    {
        using var shown = Show(Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Title, "Cat on a sofa", "Murka asleep")));

        var names = shown.View.GetVisualDescendants().OfType<Control>()
            .Select(control => AutomationProperties.GetName(control))
            .Where(name => !string.IsNullOrEmpty(name))
            .ToList();

        Assert.Contains("History", names);
        Assert.Contains("Title, was Cat on a sofa, now Murka asleep", names);
        Assert.Contains("Restore Title to Cat on a sofa", names);
        Assert.StartsWith("You edited, ", AutomationProperties.GetName(shown.View.FindControl<ListBox>("Changes")!.ContainerFromIndex(0)!));
    });

    [Fact]
    public Task TheSelectedChange_IsMarkedOnItsCard_NotBehindTheDay() => TestApp.RunAsync(() =>
    {
        using var shown = Show(Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Title, "a", "b")));
        var item = (ListBoxItem)shown.View.FindControl<ListBox>("Changes")!.ContainerFromIndex(0)!;
        var presenter = item.GetVisualChildren().OfType<ContentPresenter>().Single();

        item.IsSelected = true;
        item.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(Colors.Transparent, ((ISolidColorBrush)presenter.Background!).Color);
    });

    private static void Press(TopLevel window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private Shown Show(params ItemHistoryEntry[] entries)
    {
        sender.Entries.AddRange(entries);
        var history = new HistoryTabViewModel(sender, TestLocalizer.EnUs());
        history.SetOpen(true);
        history.SetItem(Item, null);
        Assert.True(history.Loading.IsCompleted);
        var view = new HistoryTabView { DataContext = history };
        var window = new Window { Width = 360, Height = 700, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new Shown(sender, history, view, window);
    }

    private sealed record Shown(HistorySender Sender, HistoryTabViewModel History, HistoryTabView View, Window Window) : IDisposable
    {
        public List<Button> Buttons(string name) =>
            [.. View.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains(name) && button.IsEffectivelyVisible)];

        public Button Button(string name) => Buttons(name)[0];

        public HistoryRestoreView Ask(Button button, string was, string now, DescriptiveField? second = null)
        {
            var all = button.Classes.Contains("RestoreAll");
            var first = new HistoryRestoreValue(
                MetadataKey.Of(all ? DescriptiveField.Title : second ?? DescriptiveField.Title),
                Text(MetadataChangeSource.Edited, now),
                Text(MetadataChangeSource.AI, was),
                false,
                null);
            Sender.Preview = new HistoryRestorePreview(
                HistoryTestData.Now,
                all ? [first, first with { Key = MetadataKey.Of(second!.Value) }] : [first],
                0);

            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var flyout = (Flyout)FlyoutBase.GetAttachedFlyout(button)!;
            var popup = (HistoryRestoreView)flyout.Content!;
            Dispatcher.UIThread.RunJobs();
            return popup;
        }

        public void Dispose() => Window.Close();
    }
}
