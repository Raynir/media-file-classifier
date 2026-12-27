using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.Tests.Shortcuts;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.ViewModels.Tags;
using MediaFileClassifier.Ui.Views.Tags;
using MediaFileClassifier.UseCases.Tags.GetTagUsage;

namespace MediaFileClassifier.Ui.Tests.Tags;

public class TagDialogViewTests
{
    private static readonly IReadOnlyList<TagUsage> Tags = [TagsTestBed.Tag("dog", 10, ai: 10), TagsTestBed.Tag("puppy", 4, ai: 4)];

    private static readonly TagUsageDetails Usage = new(new TagCounts(4, 4, 0, 0), ["Puppies"]);

    [Fact]
    public Task Rename_FocusesTheNameWithItsTextSelected() => TestApp.RunAsync(() =>
    {
        var view = new RenameTagDialogView { DataContext = new RenameTagDialogViewModel(TestLocalizer.EnUs(), TagName.From("puppy"), Usage, Tags) };
        using var window = Show(view);

        var box = Assert.IsType<TextBox>(window.Window.FocusManager!.GetFocusedElement());
        Assert.Equal("puppy", box.SelectedText);
        Assert.True(view.FindControl<TextBlock>("SavedSearchesText")!.IsEffectivelyVisible);
        Assert.False(view.FindControl<TextBlock>("ExistsText")!.IsEffectivelyVisible);
    });

    [Fact]
    public Task Merge_FocusesTheKeptName_AndMergeIntoTheTagBox() => TestApp.RunAsync(() =>
    {
        var localizer = TestLocalizer.EnUs();
        using (var window = Show(new MergeTagsDialogView { DataContext = new MergeTagsDialogViewModel(localizer, Tags, Tags, _ => Task.FromResult(Usage)) }))
        {
            var radio = Assert.IsType<RadioButton>(window.Window.FocusManager!.GetFocusedElement());
            Assert.True(radio.IsChecked);
        }

        using var into = Show(new MergeTagsDialogView { DataContext = new MergeTagsDialogViewModel(localizer, [Tags[1]], Tags, _ => Task.FromResult(Usage)) });
        Assert.IsType<TextBox>(into.Window.FocusManager!.GetFocusedElement());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DeleteAndUndo_FocusCancel_SoEnterChangesNothing(bool undo) => TestApp.RunAsync(() =>
    {
        var localizer = TestLocalizer.EnUs();
        TagDialogViewModel model;
        Control view;
        if (undo)
        {
            var operation = TagOperationBed.Operation(MetadataOperationKind.TagDelete, TagOperationState.Completed, null, "puppy");
            model = new UndoTagDialogViewModel(localizer, operation, new MetadataUndoCounts(4, 0, 0));
            view = new UndoTagDialogView { DataContext = model };
        }
        else
        {
            model = new DeleteTagsDialogViewModel(localizer, [TagName.From("puppy")], Usage);
            view = new DeleteTagsDialogView { DataContext = model };
        }

        var answers = new List<bool>();
        model.Answered += (_, answer) => answers.Add(answer);
        using var window = Show(view);

        Assert.Equal("CancelButton", Assert.IsType<Button>(window.Window.FocusManager!.GetFocusedElement()).Name);
        window.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal([false], answers);
    });

    [Fact]
    public Task TheList_OpensTheActionsByRightClickAndKeys() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagOperationBed([.. Tags]);
        await bed.ShowAsync();
        var list = bed.Find<ListBox>("TagList");
        var row = list.ContainerFromIndex(1)!;

        row.GetVisualDescendants().OfType<TextBlock>().First().RaiseEvent(new ContextRequestedEventArgs());
        Assert.Equal("puppy", bed.Model.CurrentRow!.Name);

        row.Focus(NavigationMethod.Tab);
        bed.Dialogs.Answer = _ => false;
        bed.Window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
        await TestWait.UntilAsync(() => bed.Dialogs.Shown.Count == 1, () => "the rename dialog");
        Assert.IsType<RenameTagDialogViewModel>(bed.Dialogs.Shown[0]);

        await TestWait.UntilAsync(() => bed.Model.DeleteCommand.CanExecute(bed.Model.Rows[0]), () => "the first dialog to close");
        Dispatcher.UIThread.RunJobs();
        list.ContainerFromIndex(1)!.Focus(NavigationMethod.Tab);
        bed.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        await TestWait.UntilAsync(() => bed.Dialogs.Shown.Count == 2, () => "the delete dialog");
        Assert.IsType<DeleteTagsDialogViewModel>(bed.Dialogs.Shown[1]);
    });

    [Fact]
    public Task TheAppsF2AndCtrlF_LeaveTheTagsPageItsOwnKeys() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagOperationBed([.. Tags]);
        var commands = DefaultKeymap.Bindings.Select(binding => binding.CommandId).Distinct().ToArray();
        new ShortcutHandler(new Keymap(KeymapTests.Registry(commands)), new ShortcutReferenceState()).Attach(bed.Window);
        await bed.ShowAsync();
        var row = bed.Find<ListBox>("TagList").ContainerFromIndex(0)!;
        bed.Model.CurrentRow = bed.Model.Rows[0];
        row.Focus(NavigationMethod.Tab);

        bed.Dialogs.Answer = _ => false;
        bed.Window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
        await TestWait.UntilAsync(() => bed.Dialogs.Shown.Count == 1, () => "the rename dialog, not the metadata editor");
        await TestWait.UntilAsync(() => bed.Model.DeleteCommand.CanExecute(bed.Model.Rows[0]), () => "the dialog to close");
        Dispatcher.UIThread.RunJobs();
        bed.Window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);

        Assert.True(bed.Find<TextBox>("FindBox").IsFocused);
    });

    private static Shown Show(Control view)
    {
        var window = new Window { Content = view, Width = 500, Height = 500 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new Shown(window);
    }

    private sealed record Shown(Window Window) : IDisposable
    {
        public void Dispose() => Window.Close();
    }
}
