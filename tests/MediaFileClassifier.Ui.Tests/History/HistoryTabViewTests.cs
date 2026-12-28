using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.Views.Details;
using static MediaFileClassifier.Ui.Tests.History.HistoryTestData;

namespace MediaFileClassifier.Ui.Tests.History;

public sealed class HistoryTabViewTests
{
    [Fact]
    public Task Keyboard_OpensACard_AndTabsThroughItsButtons() => TestApp.RunAsync(() =>
    {
        var sender = new HistorySender();
        sender.Entries.Add(Entry(
            MetadataOperationKind.Edit,
            Field(DescriptiveField.Title, "a", "b"),
            Field(DescriptiveField.Description, "c", "d"),
            Field(DescriptiveField.Summary, "e", "f"),
            Field(DescriptiveField.Notes, "g", "h")));
        var history = new HistoryTabViewModel(sender, TestLocalizer.EnUs());
        history.SetOpen(true);
        history.SetItem(Item, null);
        Assert.True(history.Loading.IsCompleted);
        var view = new HistoryTabView { DataContext = history };
        var window = new Window { Width = 360, Height = 900, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var list = view.FindControl<ListBox>("Changes")!;
        var card = (ListBoxItem)list.ContainerFromIndex(0)!;
        card.Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.ArrowRight);
        Assert.True(history.Changes[0].IsOpen);

        Press(window, PhysicalKey.Tab);
        var first = Assert.IsType<Button>(window.FocusManager!.GetFocusedElement());
        Assert.Contains("RestoreAll", first.Classes);
        Press(window, PhysicalKey.Tab);
        var second = Assert.IsType<Button>(window.FocusManager.GetFocusedElement());
        Assert.Contains("RestoreRow", second.Classes);
        Assert.True(second.FindAncestorOfType<ListBoxItem>() == card);

        window.Close();
    });

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }
}
