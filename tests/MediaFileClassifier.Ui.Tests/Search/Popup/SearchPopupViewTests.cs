#pragma warning disable RS0030 // the real clock for the code under test, as in SearchUiTests (MFC-1137)
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Views.Search;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Tests.Search.Popup;

/// <summary>
/// The search popup in the real search bar view, driven by key presses only (MFC-1140): the focus stays in the box.
/// </summary>
public sealed class SearchPopupViewTests
{
    [Fact]
    public Task Popup_ASectionRegisteredThroughTheContract_AppearsInOrderAndIsBrowsedAndChosenWithTheKeyboardAlone() => TestApp.RunAsync(() =>
    {
        var saved = new FakeSearchPopupSection(SearchPopupOrder.Saved, "Saved", "s1");
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1", "r2");
        var host = new SearchPopupViewModel([saved, recent]);
        var sender = new FakeSender();
        var source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), TimeProvider.System), sender);
        var bar = new SearchBarViewModel(source, sender, new NoPicker(), TestLocalizer.EnUs(), TimeSpan.FromSeconds(30), clock: new ManualClock(), suggestions: host);
        var view = new SearchBarView { DataContext = bar };
        var window = new Window { Content = view, Width = 500, Height = 100 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var box = view.FindControl<TextBox>("SearchBox")!;
            var popup = view.FindControl<Avalonia.Controls.Primitives.Popup>("SuggestionPopup")!;
            box.Focus();
            window.KeyTextInput("be");
            Dispatcher.UIThread.RunJobs();

            // The sections show in their order, and the box keeps the focus.
            Assert.True(popup.IsOpen);
            Assert.Equal(["Recent", "r1", "r2", "Saved", "s1"], host.Items.Select(item => item.Text));
            Assert.True(box.IsFocused);

            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("s1", host.Highlighted?.Text);

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(["s1"], saved.Activated);
            Assert.Empty(recent.Activated);
            Assert.False(popup.IsOpen);
            Assert.True(box.IsFocused);
            Assert.Equal("be", box.Text);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Popup_Escape_ClosesThePopupFirst_AndKeepsTheText() => TestApp.RunAsync(() =>
    {
        var host = new SearchPopupViewModel([new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a")]);
        var sender = new FakeSender();
        var source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), TimeProvider.System), sender);
        var bar = new SearchBarViewModel(source, sender, new NoPicker(), TestLocalizer.EnUs(), TimeSpan.FromSeconds(30), clock: new ManualClock(), suggestions: host);
        var view = new SearchBarView { DataContext = bar };
        var window = new Window { Content = view, Width = 500, Height = 100 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            view.FindControl<TextBox>("SearchBox")!.Focus();
            window.KeyTextInput("be");
            Dispatcher.UIThread.RunJobs();
            Assert.True(host.IsOpen);

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.False(host.IsOpen);
            Assert.Equal("be", bar.Text);

            // With the popup closed, Esc clears the box as before the popup existed.
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, bar.Text);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Popup_EnterWithoutHighlight_SearchesTheTextAtOnce_AndClosesThePopup() => TestApp.RunAsync(() =>
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a");
        var host = new SearchPopupViewModel([section]);
        var sender = new FakeSender();
        var source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), TimeProvider.System), sender);
        var bar = new SearchBarViewModel(source, sender, new NoPicker(), TestLocalizer.EnUs(), TimeSpan.FromSeconds(30), clock: new ManualClock(), suggestions: host);
        var view = new SearchBarView { DataContext = bar };
        var window = new Window { Content = view, Width = 500, Height = 100 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            view.FindControl<TextBox>("SearchBox")!.Focus();
            window.KeyTextInput("be");
            Dispatcher.UIThread.RunJobs();
            Assert.True(host.IsOpen);

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.False(host.IsOpen);
            Assert.Empty(section.Activated);
            Assert.Equal("be", source.Text);
        }
        finally
        {
            window.Close();
        }
    });

    private sealed class NoPicker : IReferenceImagePicker
    {
        public Task<PickedImage?> PickAsync() => Task.FromResult<PickedImage?>(null);
    }
}
