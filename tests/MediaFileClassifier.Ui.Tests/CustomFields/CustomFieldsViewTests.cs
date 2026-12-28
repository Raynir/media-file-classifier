using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.ViewModels.CustomFields;
using MediaFileClassifier.Ui.Views.CustomFields;

namespace MediaFileClassifier.Ui.Tests.CustomFields;

public sealed class CustomFieldsViewTests
{
    [Fact]
    public Task TheDialogOpensOnTheFirstField_AndAltDownMovesIt() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Choice, 0, "Wedding");
        bed.Add("Source", CustomFieldType.Text);
        await bed.Model.LoadAsync();
        var view = new CustomFieldsView { DataContext = bed.Model };
        var window = new Window { Content = view, Width = 780, Height = 600 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Event", view.FindControl<TextBox>("NameBox")!.Text);
        var list = view.FindControl<ListBox>("FieldList")!;
        var first = list.ContainerFromIndex(0)!;
        Assert.True(first.IsFocused);
        Assert.Single(view.FindControl<ListBox>("ChoiceList")!.GetVisualDescendants().OfType<ListBoxItem>());

        window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
        await TestWait.UntilAsync(() => bed.Model.Fields[1].Name == "Event", () => string.Join(", ", bed.Model.Fields.Select(row => row.Name)));

        window.Close();
    });

    [Fact]
    public Task AltDownMovesAChoice() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Choice, 0, "Wedding", "Birthday");
        await bed.Model.LoadAsync();
        var view = new CustomFieldsView { DataContext = bed.Model };
        var window = new Window { Content = view, Width = 780, Height = 600 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        view.FindControl<ListBox>("ChoiceList")!.ContainerFromIndex(0)!.Focus();

        window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
        await TestWait.UntilAsync(() => bed.Model.Editor!.Choices[1].Name == "Wedding", () => "the choice didn't move");
        window.Close();
    });

    [Fact]
    public Task WithoutFields_TheDialogOpensOnAddField() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        await bed.Model.LoadAsync();
        var view = new CustomFieldsView { DataContext = bed.Model };
        var window = new Window { Content = view, Width = 780, Height = 600 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(view.FindControl<Button>("EmptyAddButton")!.IsFocused);
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ADeleteQuestionFocusesCancel(bool choice) => TestApp.RunAsync(() =>
    {
        Control view = choice
            ? new DeleteChoiceQuestionView { DataContext = new DeleteChoiceQuestionViewModel("Delete the choice?", "2 items use it.", []) }
            : new DeleteFieldQuestionView { DataContext = new DeleteFieldQuestionViewModel("Delete the field?", "Its values are deleted too.", "Undo it later.") };
        var window = new Window { Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(view.FindControl<Button>("CancelButton")!.IsFocused);
        window.Close();
    });
}
