using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.Ui.ViewModels.Tags;
using MediaFileClassifier.Ui.Views.Tags;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.Metadata.History.Pruning;
using MediaFileClassifier.UseCases.Tags.ChangeTagRules;
using MediaFileClassifier.UseCases.Tags.GetTagOperations;
using MediaFileClassifier.UseCases.Tags.GetTagOverview;
using MediaFileClassifier.UseCases.Tags.GetTagUsage;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediaFileClassifier.UseCases.Tags.ResumeTagOperation;
using MediaFileClassifier.UseCases.Tags.StartTagOperation;
using MediaFileClassifier.UseCases.Tags.StopTagOperation;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;

namespace MediaFileClassifier.Ui.Tests.Tags;

/// <summary>The Tags page with its operations: a fake sender, fake dialogs and the real monitor and queue.</summary>
internal sealed class TagOperationBed : IDisposable
{
    public TagOperationBed(params TagUsage[] tags)
    {
        Sender = new OperationSender { Tags = tags };
        var identity = MediaFileClassifier.Domain.Libraries.Library.Create("Photos", DateTimeOffset.UnixEpoch);
        var library = DispatchProxy.Create<IOpenLibrary, Proxy>();
        var items = DispatchProxy.Create<IMediaItemRepository, TagsTestBed.ItemsProxy>();
        var jobs = DispatchProxy.Create<IJobRepository, Proxy>();
        var scheduler = DispatchProxy.Create<IJobScheduler, Proxy>();
        var jobSystem = DispatchProxy.Create<IJobSystem, Proxy>();
        ((Proxy)(object)library).Answer = name => name switch
        {
            "get_Items" => items,
            "get_Library" => identity,
            "get_Layout" => LibraryLayout.FromDirectory(@"D:\Photos.mfc"),
            _ => throw new NotSupportedException(name),
        };
        ((Proxy)(object)jobs).Answer = _ => ReadJobsAsync();
        var jobLibrary = DispatchProxy.Create<IOpenLibrary, Proxy>();
        ((Proxy)(object)jobLibrary).Answer = name => name == "get_Jobs" ? jobs : throw new NotSupportedException(name);
        ((Proxy)(object)scheduler).Answer = _ => jobLibrary;
        ((Proxy)(object)jobSystem).Answer = _ => scheduler;
        var progress = DispatchProxy.Create<IJobProgress, Proxy>();
        ((Proxy)(object)progress).Answer = name =>
        {
            var args = ((Proxy)(object)progress).Args;
            if (name == "add_Changed")
            {
                jobsChanged += (EventHandler)args![0]!;
            }
            else if (name == "remove_Changed")
            {
                jobsChanged -= (EventHandler)args![0]!;
            }

            return null;
        };
        Session = new FakeSession(library);
        var session = Session;
        Queue = new TagOperationQueue(Clock, NullLogger<TagOperationQueue>.Instance);
        var localizer = TestLocalizer.EnUs();
        Monitor = new TagOperationMonitor(Sender, session, Notifications, localizer, Queue, Dialogs, pages: Navigator);
        Model = new TagsViewModel(
            Sender, session, localizer, Navigator, new InMemorySettingsStore { IsLibraryOpen = true }, Clock,
            monitor: Monitor, dialogs: Dialogs, jobSystem: jobSystem, jobs: progress, notifications: Notifications);
        View = new TagsView { DataContext = Model };
        Window = new Window { Content = View, Width = 900, Height = 600 };
    }

    public ManualClock Clock { get; } = new();

    public TagsTestBed.RecordingNavigator Navigator { get; } = new();

    public OperationSender Sender { get; }

    public TagOperationQueue Queue { get; }

    public FakeDialogs Dialogs { get; } = new();

    public RecordingNotifications Notifications { get; } = new();

    public TagOperationMonitor Monitor { get; }

    public TagsViewModel Model { get; }

    public TagsView View { get; }

    public Window Window { get; }

    public bool ImportRuns { get; set; }

    public T Find<T>(string name)
        where T : Control => View.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    public async Task ShowAsync()
    {
        Window.Show();
        await Model.ActivateAsync();
        await Model.ImportCheck;
        await Monitor.Loading;
        await Model.Rules.Loading;
        Dispatcher.UIThread.RunJobs();
    }

    public TagRowViewModel Row(string name) => Model.Rows.Single(row => row.Name == name);

    private EventHandler? jobsChanged;

    public FakeSession Session { get; }

    public void RaiseJobsChanged() => jobsChanged?.Invoke(this, EventArgs.Empty);

    // Holds the next reads of the jobs, so that a test can change them while one runs.
    public TaskCompletionSource? JobsGate { get; set; }

    public int JobReads { get; private set; }

    private async Task<IReadOnlyList<ProcessingJob>> ReadJobsAsync()
    {
        IReadOnlyList<ProcessingJob> jobs = ImportRuns
            ? [new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = PackageImportJobs.Job, Description = "Import", CreatedAt = DateTimeOffset.UnixEpoch }]
            : [];
        JobReads++;
        if (JobsGate is { } gate)
        {
            await gate.Task;
        }

        return jobs;
    }

    public async Task RefreshAsync()
    {
        await Monitor.RefreshAsync();
        await Model.Rules.Loading;
        Dispatcher.UIThread.RunJobs();
    }

    // The queue reports from its job's thread; only the job can, so the tests call what it calls.
    public void Report(TagOperation operation, int done, int total) =>
        typeof(TagOperationQueue).GetMethod("Report", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(Queue, [new TagOperationProgress(operation.OperationId, false, done, total)]);

    public static TagOperation Operation(MetadataOperationKind kind, TagOperationState state, string? target, params string[] sources) => new()
    {
        Kind = kind,
        Sources = [.. sources.Select(TagName.From)],
        Target = target is null ? null : TagName.From(target),
        State = state,
        ChangedAt = DateTimeOffset.UnixEpoch,
    };

    public void Dispose()
    {
        Window.Close();
        Model.Dispose();
        Monitor.Dispose();
    }

    internal sealed class OperationSender : FakeSender
    {
        public IReadOnlyList<TagUsage> Tags { get; set; } = [];

        public List<TagOperation> Operations { get; } = [];

        public HistoryRetention Retention { get; set; }

        public List<object> Sent { get; } = [];

        public Exception? UsageError { get; set; }

        // Runs on the thread of each read of the operations, before it answers.
        public Action? ReadingOperations { get; set; }

        public TagUsageDetails Usage { get; set; } = new(new TagCounts(3, 2, 1, 0), []);

        public MetadataUndoCounts Undo { get; set; } = new(3, 0, 0);

        public List<TagRule> Rules { get; } = [];

        public Exception? RulesError { get; set; }

        public TagOperationOutcome Outcome { get; set; } = TagOperationOutcome.Queued;

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetTagOverviewQuery:
                    return Tags;
                case GetTagOperationsQuery:
                    ReadingOperations?.Invoke();
                    return Operations.ToList();
                case GetHistorySettingsQuery:
                    return new HistorySettings(Retention, DateTimeOffset.UnixEpoch);
                case GetTagRulesQuery:
                    return RulesError is null ? new TagRuleSet(Rules) : throw RulesError;
                case AddTagRuleCommand or RevertTagRulesCommand:
                    Sent.Add(request);
                    return new TagRuleResult([]);
                case RemoveTagRulesCommand remove:
                    Sent.Add(request);
                    var removed = Rules.Where(rule => remove.Sources.Contains(rule.Source)).ToList();
                    Rules.RemoveAll(removed.Contains);
                    return new TagRuleResult([.. removed.Select(rule => new TagRuleChange(rule.Source, rule, null))]);
                case GetTagUsageQuery:
                    return UsageError is null ? Usage : throw UsageError;
                case PreviewTagUndoQuery:
                    return Undo;
                case StopTagOperationCommand:
                    Sent.Add(request);
                    return true;
                case MergeTagsCommand or DeleteTagsCommand or ContinueTagOperationCommand or UndoTagOperationCommand:
                    Sent.Add(request);
                    return new TagOperationResult(Outcome, Outcome == TagOperationOutcome.Queued ? Id<MetadataOperation>.New() : null);
                default:
                    return base.Handle(request);
            }
        }
    }

    internal sealed class FakeDialogs : ITagDialogs
    {
        public List<TagDialogViewModel> Shown { get; } = [];

        public Func<TagDialogViewModel, bool> Answer { get; set; } = _ => true;

        public Task<bool> ShowAsync(TagDialogViewModel dialog)
        {
            Shown.Add(dialog);
            return Task.FromResult(Answer(dialog));
        }
    }

    internal sealed class RecordingNotifications : INotificationService
    {
        public List<Notification> Shown { get; } = [];

        public void Notify(Notification notification) => Shown.Add(notification);
    }

    internal sealed class FakeSession(IOpenLibrary library) : ILibrarySession
    {
        public event EventHandler? CurrentChanged;

        public IOpenLibrary? Current { get; private set; } = library;

        public Task SetCurrentAsync(IOpenLibrary? next)
        {
            Current = next;
            CurrentChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    internal class Proxy : DispatchProxy
    {
        public Func<string, object?> Answer { get; set; } = name => throw new NotSupportedException(name);

        public object?[]? Args { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Args = args;
            return Answer(targetMethod!.Name);
        }
    }
}
