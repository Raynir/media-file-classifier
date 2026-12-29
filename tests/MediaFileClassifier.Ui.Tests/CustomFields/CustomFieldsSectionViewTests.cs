using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Controls;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.Views.Details;

namespace MediaFileClassifier.Ui.Tests.CustomFields;

/// <summary>
/// The inputs of the "My fields" section on screen (MFC-517).
/// </summary>
public sealed class CustomFieldsSectionViewTests
{
    [Fact]
    public Task EveryType_HasItsInput_WithItsName() => TestApp.RunAsync(async () =>
    {
        var (window, view, editor) = await ShowAsync(new FieldsSender());

        var names = view.GetVisualDescendants().OfType<Control>()
            .Where(control => control is TextBox or AutoCompleteBox or RatingInput && control.IsEffectivelyVisible)
            .Select(Avalonia.Automation.AutomationProperties.GetName)
            .Where(name => name is not null)
            .ToList();

        Assert.Equal(["Source", "Distance in km", "Taken over on", "Event", "Rating, No rating"], names);
        Assert.Equal(5, editor.CustomFields.Inputs.Count);
        window.Close();
    });

    [Fact]
    public Task AltDown_OpensTheChoices_AndTheNewOneIsLast() => TestApp.RunAsync(async () =>
    {
        var (window, view, editor) = await ShowAsync(new FieldsSender());
        var box = view.GetVisualDescendants().OfType<AutoCompleteBox>().Single(candidate => candidate.IsEffectivelyVisible);
        var text = box.GetVisualDescendants().OfType<TextBox>().First();
        text.Focus();

        window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(box.IsDropDownOpen);
        var input = editor.CustomFields.Inputs.Single(candidate => candidate.IsChoice);
        window.KeyTextInput("Picnic");
        await TestWait.UntilAsync(() => input.Text == "Picnic", () => input.Text);
        Assert.Equal("Add \"Picnic\"", input.Options[^1].Label);
        window.Close();
    });

    [Fact]
    public Task TheRating_TakesKeys_AndAClickOnTheSetStarClears() => TestApp.RunAsync(async () =>
    {
        var (window, view, editor) = await ShowAsync(new FieldsSender());
        var stars = view.GetVisualDescendants().OfType<RatingInput>().Single(candidate => candidate.IsEffectivelyVisible);
        var input = editor.CustomFields.Inputs.Single(candidate => candidate.IsRating);
        stars.Focus();

        Press(window, Key.D4, PhysicalKey.Digit4);
        Assert.Equal(4, input.Stars);
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal(5, input.Stars);
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(4, input.Stars);
        Press(window, Key.Delete, PhysicalKey.Delete);
        Assert.Equal(0, input.Stars);

        stars.Pick(3);
        Assert.Equal(3, input.Stars);
        stars.Pick(3);
        Assert.Equal(0, input.Stars);
        window.Close();
    });

    [Fact]
    public Task WithoutFields_ShowsTheLineAboutThem() => TestApp.RunAsync(async () =>
    {
        var sender = new FieldsSender();
        sender.Fields.Clear();

        var (window, view, _) = await ShowAsync(sender);

        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), block =>
            block.IsEffectivelyVisible && block.Text == "Add your own fields, such as Event or Rating.");
        window.Close();
    });

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<(Window Window, CustomFieldsSectionView View, MetadataEditorViewModel Editor)> ShowAsync(FieldsSender sender)
    {
        var editor = new MetadataEditorViewModel(sender, TestLocalizer.EnUs());
        await editor.LoadAsync(sender.Item);
        var view = new CustomFieldsSectionView { DataContext = editor.CustomFields };
        var window = new Window { Content = view, Width = 420, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, view, editor);
    }
}
