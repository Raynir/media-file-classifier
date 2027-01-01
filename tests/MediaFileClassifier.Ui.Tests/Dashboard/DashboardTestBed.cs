using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Dashboard;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.Ui.Views.Dashboard;
using MediaFileClassifier.UseCases.Activity.GetActivityPage;
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Libraries.GetIndexedFolders;

namespace MediaFileClassifier.Ui.Tests.Dashboard;

/// <summary>
/// A dashboard with the elements a test adds, over a fake library and a manual clock.
/// </summary>
internal sealed class DashboardTestBed : IDisposable
{
    public DashboardTestBed(Action<DashboardViewModel> register)
    {
        Session = new FakeSession { Current = NewLibrary("Family") };
        Model = new DashboardViewModel(
            [new Contributor(register)], Sender, Session, TestLocalizer.EnUs(), Regions, Layout, Clock, jobs: Jobs);
    }

    public ManualClock Clock { get; } = new();

    public PageSender Sender { get; } = new();

    public FakeSession Session { get; }

    public FakeJobProgress Jobs { get; } = new();

    public ShellRegions Regions { get; } = new();

    public ShellLayout Layout { get; } = new();

    public DashboardViewModel Model { get; }

    public Window? Window { get; private set; }

    public DashboardView View => (DashboardView)Window!.Content!;

    public ChangesProxy Items => (ChangesProxy)(object)Session.Current!.Items;

    public ChangesProxy Folders => (ChangesProxy)(object)Session.Current!.Folders;

    public static IOpenLibrary NewLibrary(string name)
    {
        var library = DispatchProxy.Create<IOpenLibrary, LibraryProxy>();
        ((LibraryProxy)(object)library).Library = Library.Create(name, DateTimeOffset.UnixEpoch);
        return library;
    }

    /// <summary>
    /// Shows the page in the browser's place and lets its first loads end.
    /// </summary>
    public void Show()
    {
        Regions.Browser = Model;
        _ = Model.ActivateAsync();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Shows the view in a window of the given width, then the page.
    /// </summary>
    public void ShowView(double width = 1000)
    {
        Window = new Window { Content = new DashboardView { DataContext = Model }, Width = width, Height = 800 };
        Window.Show();
        Show();
    }

    public void Advance(int milliseconds)
    {
        Clock.Advance(milliseconds);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Changes an item of the library, as an import does.
    /// </summary>
    public void ChangeItems()
    {
        Items.Raise();
        Dispatcher.UIThread.RunJobs();
    }

    public void RunImport(bool isRunning)
    {
        Jobs.Set(isRunning ? new ProgressSummary([new JobProgress(Id<ProcessingJob>.New(), ImportStages.ImportJob, "Import", [], null)], null) : ProgressSummary.Empty);
        Dispatcher.UIThread.RunJobs();
    }

    public void Dispose()
    {
        Window?.Close();
        Model.Dispose();
    }

    /// <summary>
    /// Figures that a test sets, with a count of how often they were read.
    /// </summary>
    internal sealed class Source<TFigures>
        where TFigures : class
    {
        public TFigures? Figures { get; set; }

        public Exception? Error { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        public int Reads { get; private set; }

        public CancellationToken LastToken { get; private set; }

        public async Task<TFigures?> LoadAsync(CancellationToken cancellationToken)
        {
            Reads++;
            LastToken = cancellationToken;
            var figures = Figures;
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            return Error is null ? figures : throw Error;
        }
    }

    internal sealed class PageSender : FakeSender
    {
        public int Folders { get; set; } = 1;

        public int FinishedImports { get; set; } = 1;

        protected override object? Handle(object request) => request switch
        {
            GetIndexedFoldersQuery => (IReadOnlyList<IndexedFolderSummary>)[.. Enumerable.Repeat<IndexedFolderSummary>(null!, Folders)],
            GetActivityPageQuery query when query.Filter.Types?.Single() == ActivityEventType.Import => new ActivityPage([], FinishedImports),
            _ => base.Handle(request),
        };
    }

    internal sealed class FakeSession : ILibrarySession
    {
        public event EventHandler? CurrentChanged;

        public IOpenLibrary? Current { get; set; }

        public Task SetCurrentAsync(IOpenLibrary? library)
        {
            Current = library;
            CurrentChanged?.Invoke(this, EventArgs.Empty);
            Dispatcher.UIThread.RunJobs();
            return Task.CompletedTask;
        }
    }

    internal class LibraryProxy : DispatchProxy
    {
        private readonly IMediaItemRepository items = Create<IMediaItemRepository, ChangesProxy>();
        private readonly IDuplicateGroupRepository duplicates = Create<IDuplicateGroupRepository, ChangesProxy>();
        private readonly IAnalyzerStateRepository analysis = Create<IAnalyzerStateRepository, ChangesProxy>();
        private readonly IFolderRepository folders = Create<IFolderRepository, ChangesProxy>();

        public Library? Library { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_Library" => Library,
            "get_Items" => items,
            "get_Duplicates" => duplicates,
            "get_AnalyzerStates" => analysis,
            "get_Folders" => folders,
            _ => throw new NotSupportedException(targetMethod?.Name),
        };
    }

    /// <summary>
    /// A repository of which only the Changed event works.
    /// </summary>
    internal class ChangesProxy : DispatchProxy
    {
        private EventHandler? changed;

        public bool IsFollowed => changed is not null;

        public void Raise() => changed?.Invoke(this, EventArgs.Empty);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "add_Changed":
                    changed += (EventHandler)args![0]!;
                    return null;
                case "remove_Changed":
                    changed -= (EventHandler)args![0]!;
                    return null;
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }

    private sealed class Contributor(Action<DashboardViewModel> register) : IDashboardContributor
    {
        public void Register(DashboardViewModel dashboard) => register(dashboard);
    }
}
