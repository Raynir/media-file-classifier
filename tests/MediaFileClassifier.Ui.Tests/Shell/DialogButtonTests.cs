using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Views.Browser;
using MediaFileClassifier.Ui.Views.Collections;
using MediaFileClassifier.Ui.Views.CustomFields;
using MediaFileClassifier.Ui.Views.Libraries;
using MediaFileClassifier.Ui.Views.Review;
using MediaFileClassifier.Ui.Views.SavedSearches;
using MediaFileClassifier.Ui.Views.Settings;
using MediaFileClassifier.Ui.Views.Tags;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// The buttons of the dialogs: the action first and Cancel last (D1473), one main button, red for an answer that
/// deletes (D1474), and the focus never on a deleting answer.
/// </summary>
public sealed class DialogButtonTests
{
    private static readonly Dictionary<string, Func<Control>> Dialogs = new()
    {
        ["RemoveItems"] = () => new RemoveItemsConfirmationView(),
        ["RemoveAppData"] = () => new RemoveAppDataConfirmationView(),
        ["DeleteCollection"] = () => new DeleteCollectionView(),
        ["DeleteSavedSearch"] = () => new DeleteSavedSearchView(),
        ["DeleteField"] = () => new DeleteFieldQuestionView(),
        ["DeleteChoice"] = () => new DeleteChoiceQuestionView(),
        ["DeleteTags"] = () => new DeleteTagsDialogView(),
        ["CollectionName"] = () => new CollectionNameView(),
        ["CollectionPicker"] = () => new CollectionPickerView(),
        ["MoveCollection"] = () => new MoveCollectionView(),
        ["RenameTag"] = () => new RenameTagDialogView(),
        ["MergeTags"] = () => new MergeTagsDialogView(),
        ["AddTagRule"] = () => new AddTagRuleDialogView(),
        ["UndoTag"] = () => new UndoTagDialogView(),
        ["AcceptPage"] = () => new AcceptPageConfirmationView(),
        ["SavedSearchName"] = () => new SavedSearchNameView(),
    };

    [Theory]
    [InlineData("RemoveItems", "RemoveButton", "CancelButton", "accent")]
    [InlineData("RemoveAppData", "RemoveButton", "CancelButton", "Danger")]
    [InlineData("DeleteCollection", "DeleteButton", "CancelButton", "Danger")]
    [InlineData("DeleteSavedSearch", "DeleteButton", "CancelButton", "Danger")]
    [InlineData("DeleteField", "ConfirmButton", "CancelButton", "Danger")]
    [InlineData("DeleteChoice", "ConfirmButton", "CancelButton", "Danger")]
    [InlineData("DeleteTags", "ConfirmButton", "CancelButton", "Danger")]
    [InlineData("CollectionName", "ConfirmButton", "CancelButton", "accent")]
    [InlineData("CollectionPicker", "OkButton", "CancelButton", "accent")]
    [InlineData("MoveCollection", "MoveButton", "CancelButton", "accent")]
    [InlineData("RenameTag", "ConfirmButton", "CancelButton", "accent")]
    [InlineData("MergeTags", "ConfirmButton", "CancelButton", "accent")]
    [InlineData("AddTagRule", "ConfirmButton", "CancelButton", "accent")]
    [InlineData("UndoTag", "ConfirmButton", "CancelButton", "accent")]
    [InlineData("AcceptPage", "AcceptButton", "CancelButton", "accent")]
    [InlineData("SavedSearchName", "ConfirmButton", "CancelButton", "accent")]
    public Task Dialog_PutsTheMainButtonFirst_AndCancelLast(string dialog, string main, string cancel, string style) => RunAsync(
        Dialogs[dialog],
        (window, view) =>
        {
            var action = Find(view, main);
            var last = Find(view, cancel);

            Assert.True(action.TranslatePoint(default, view)!.Value.X < last.TranslatePoint(default, view)!.Value.X);
            Assert.Contains(style, action.Classes);
            Assert.DoesNotContain("accent", last.Classes);
            Assert.DoesNotContain("Danger", last.Classes);

            var focused = DialogFocus.FocusInitial(window);
            Assert.False(focused is Button button && button.Classes.Contains("Danger"), $"{dialog} focuses a deleting answer.");
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavingQuestion_WithTheSafeAnswerLast_StaysOnEscape_AndOnEnter(bool escape)
    {
        bool? answer = null;
        await TestApp.RunAsync(async () =>
        {
            var owner = new Window();
            owner.Show();
            var dialog = new LibraryMessageWindow("Leave?", "Stay", "Leave").WithSafeAnswerLast();
            var result = dialog.ShowDialog<bool?>(owner);
            Dispatcher.UIThread.RunJobs();

            var stay = Find(dialog, "PrimaryButton");
            var leave = Find(dialog, "SecondaryButton");
            Assert.True(leave.TranslatePoint(default, dialog)!.Value.X < stay.TranslatePoint(default, dialog)!.Value.X);
            Assert.Same(stay, DialogFocus.FocusInitial(dialog));

            dialog.KeyPressQwerty(escape ? PhysicalKey.Escape : PhysicalKey.Enter, RawInputModifiers.None);
            answer = await result;
            owner.Close();
        });

        Assert.True(answer);
    }

    private static Button Find(Visual root, string name) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static Task RunAsync(Func<Control> createContent, Action<Window, Control> assert) => TestApp.RunAsync(() =>
    {
        var view = createContent();
        var window = new Window { Content = view, Width = 600, Height = 500 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        assert(window, view);
        window.Close();
    });
}
