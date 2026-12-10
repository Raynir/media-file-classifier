using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Search.Popup;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Tests.Search;

/// <summary>
/// What the popup is asked while the user types (E09-S07-T02): the text changes first and the caret moves right after,
/// and the suggestions follow the word at the caret, so the popup has to be asked again with the new caret.
/// </summary>
public sealed class SearchBarCaretTests
{
    [Fact]
    public Task Typing_AsksTheClosedPopupAgainWithTheNewCaret_AndALaterCaretMoveDoesNotOpenIt() => TestApp.RunAsync(() =>
    {
        var sender = new FakeSender();
        var source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), new ManualClock()), sender, new FilterRegistry([]));
        var section = new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a") { Modes = SearchPopupMode.Typing };
        var popup = new SearchPopupViewModel([section]);
        var bar = new SearchBarViewModel(source, sender, new NoPicker(), TestLocalizer.EnUs(), TimeSpan.FromHours(1), clock: new ManualClock(), suggestions: popup);
        popup.SetBoxFocus(true);

        // What the text box does for a typed letter: the text, then the caret.
        bar.Text = "s";
        bar.CaretIndex = 1;

        Assert.Equal(new SearchPopupContext("s", 1), section.Asked[^1]);
        Assert.True(popup.IsOpen);

        // The user closes the popup; a caret move by itself (a click in the text) leaves it closed.
        popup.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        bar.CaretIndex = 0;
        Assert.False(popup.IsOpen);
        return Task.CompletedTask;
    });

    private sealed class NoPicker : IReferenceImagePicker
    {
        public Task<PickedImage?> PickAsync() => Task.FromResult<PickedImage?>(null);
    }
}
