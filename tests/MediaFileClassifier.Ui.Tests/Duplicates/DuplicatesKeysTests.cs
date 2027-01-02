using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Duplicates;
using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.Ui.Views.Duplicates;
using MediaFileClassifier.UseCases.Duplicates.Resolution.IgnoreDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionHistory;
using MediaFileClassifier.UseCases.Duplicates.Review;

namespace MediaFileClassifier.Ui.Tests.Duplicates;

public sealed class DuplicatesKeysTests
{
    [Fact]
    public Task ZAndI_RunTheirCommandsFromThePage() => RunAsync((window, view, model, sender) =>
    {
        Assert.True(view.FindControl<ListBox>("GroupList")!.Focus());

        // Zoom compare is on, so Z leaves it.
        model.Comparison.IsZoomMode = true;
        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.None);
        Assert.False(model.Comparison.IsZoomMode);

        window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(model.Groups[0].Summary.Id, sender.Ignored?.GroupId);
    });

    [Fact]
    public Task ZAndI_DoNothingOnADropDownOrAButton_OrOutsideThePage() => RunAsync((window, view, model, sender) =>
    {
        var button = (Button)((Panel)window.Content!).Children[1];
        foreach (var control in new Control[] { view.FindControl<ComboBox>("SortBox")!, button })
        {
            Assert.True(control.Focus());
            model.Comparison.IsZoomMode = true;

            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.True(model.Comparison.IsZoomMode);
            Assert.Null(sender.Ignored);
        }
    });

    [Fact]
    public Task ZAndI_DoNothingOnTheHistoryTab() => RunAsync((window, view, model, sender) =>
    {
        model.ShowHistoryCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        view.Focusable = true;
        Assert.True(view.Focus());

        window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.True(model.IsHistoryShown);
        Assert.Null(sender.Ignored);
    });

    [Fact]
    public Task ALetterTypedInATextFieldOfThePage_RunsNothing() => RunAsync((window, view, model, sender) =>
    {
        // The page has no text field of its own today; one among the open groups keeps its letters (D116).
        var box = new TextBox();
        ((Grid)view.FindControl<ListBox>("GroupList")!.Parent!).Children.Add(box);
        Assert.True(box.Focus());

        window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        window!.KeyTextInput("i");
        Dispatcher.UIThread.RunJobs();

        Assert.Null(sender.Ignored);
        Assert.Equal("i", box.Text);
    });

    private static Task RunAsync(Action<Window, DuplicatesView, DuplicatesViewModel, Sender> test) => TestApp.RunAsync(async () =>
    {
        var sender = new Sender();
        var model = new DuplicatesViewModel(
            sender, new FakeBrowserSession(open: false), TestLocalizer.EnUs(), DuplicateTestBed.Comparison(sender), new NoDialogs(), post: action => action());
        await model.RefreshAsync();

        var view = new DuplicatesView { DataContext = model };
        var window = new Window { Width = 1300, Height = 900, Content = new Panel { Children = { view, new Button { Content = "outside" } } } };
        var registry = new CommandRegistry(
            [new DuplicateCommands(new Lazy<DuplicatesViewModel>(model))], TestLocalizer.EnUs(), new Commands.FakeCapabilityGate());
        new ShortcutHandler(new Keymap(registry), new ShortcutReferenceState()).Attach(window);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            test(window, view, model, sender);
        }
        finally
        {
            window.Close();
        }
    });

    private sealed class Sender : FakeSender
    {
        private readonly DuplicateGroupSummary group = new(
            Id<DuplicateGroup>.New(), DuplicateGroupType.Exact, 2, 10, new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));

        public IgnoreDuplicateGroupCommand? Ignored { get; private set; }

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetDuplicateGroupsQuery query:
                    return DuplicateGroupList.Create([group], query.Sort, query.Filter);
                case GetDuplicateResolutionHistoryQuery:
                    return DuplicateResolutionHistory.Empty;
                case IgnoreDuplicateGroupCommand ignore:
                    Ignored = ignore;
                    return Id<DuplicateResolution>.New();
                default:
                    return null;
            }
        }
    }

    private sealed class NoDialogs : IDuplicateResolutionDialogs
    {
        public Task<ResolveGroupAnswer> ResolveAsync(ResolveGroupDialogViewModel dialog) => Task.FromResult(ResolveGroupAnswer.Cancel);

        public Task<bool> ResolveAllAsync(BulkResolveDialogViewModel dialog) => Task.FromResult(false);

        public Task ShowReportAsync(TrashReportViewModel report) => Task.CompletedTask;
    }
}
