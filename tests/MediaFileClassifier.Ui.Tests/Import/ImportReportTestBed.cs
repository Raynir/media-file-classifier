using System.Reflection;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Search;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.LibraryPackages.ImportReport;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using MediaFileClassifier.UseCases.LibraryPackages.UndoImport;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>
/// A real library in a temporary folder with a filled report store, and the Report page over it. Queries go to the real
/// handlers; the resolve commands and the package's details are answered and recorded here.
/// </summary>
internal sealed class ImportReportTestBed : IAsyncDisposable
{
    public static readonly DateTimeOffset T0 = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    private ImportReportViewModel? page;

    private ImportReportTestBed(bool fullStack)
    {
        App = fullStack
            ? TestServices.Build(fullStack: true, configure: services => services.AddSearch())
            : TestServices.Build(configure: services => services.AddSingleton<IJobProgress>(new FakeJobProgress()));
    }

    public TestServices App { get; }

    public RecordingSender Sender { get; private set; } = null!;

    public RecordingLibraryView LibraryView { get; } = new();

    public RecordingDialogs Dialogs { get; } = new();

    public FakeFileDialogs Files { get; } = new();

    public FakeTextClipboard Clipboard { get; } = new();

    /// <summary>Gets or sets whether the next report has a pre-import backup, so it can be undone.</summary>
    public bool HasBackup { get; set; }

    /// <summary>Gets or sets the time the page sees.</summary>
    public DateTimeOffset Now { get; set; } = T0.AddHours(1);

    public IndexedFolder Folder { get; private set; } = null!;

    public IOpenLibrary Library => App.Services.GetRequiredService<ILibrarySession>().Current!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private HeldSession? session;

    private HeldSession Session => session ??= new HeldSession(App.Services.GetRequiredService<ILibrarySession>());

    public ImportReportViewModel Page => page ??= new ImportReportViewModel(new ImportReportContext(
        Session,
        Sender,
        TestLocalizer.EnUs(),
        LibraryView,
        Dialogs: Dialogs,
        Files: Files,
        Clipboard: Clipboard,
        Clock: new BedClock(this)));

    /// <param name="fullStack">Whether the app's real view parts work, the library view and search too.</param>
    public static async Task<ImportReportTestBed> CreateAsync(bool fullStack = false)
    {
        var bed = new ImportReportTestBed(fullStack);
        await bed.App.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", bed.App.Root), Token);
        var path = Path.Combine(bed.App.Root, "photos");
        bed.Folder = IndexedFolder.Create(bed.Library.Library.Id, path, path, T0);
        await bed.Library.Folders.AddAsync(bed.Folder, Token);
        bed.Sender = new RecordingSender(bed.App.Services.GetRequiredService<ISender>());
        return bed;
    }

    public async Task<IReadOnlyList<MediaItem>> AddItemsAsync(int count, Action<int, MediaItem>? change = null, string prefix = "i")
    {
        var items = Enumerable.Range(0, count)
            .Select(index =>
            {
                var item = MediaItem.Discover(Folder.Id, RelativePath.From($"{prefix}{index:D3}.jpg"), MediaType.Image, 1, T0, T0, null, T0.AddMinutes(-index));
                item.ChangeStatus(MediaItemStatus.Pending, T0);
                item.ChangeStatus(MediaItemStatus.Indexed, T0);
                change?.Invoke(index, item);
                return item;
            })
            .ToList();
        await Library.Items.AddRangeAsync(items, Token);
        return items;
    }

    public Task ReplaceAsync(
        IReadOnlyList<PackageImportItem>? items = null,
        IReadOnlyList<PackageImportMatch>? matches = null,
        IReadOnlyList<PackageImportConflict>? conflicts = null,
        PackageImportSummary? summary = null) =>
        Library.ImportReport.ReplaceAsync(
            new PackageImportReport(
                new PackageImport
                {
                    Id = Guid.CreateVersion7(),
                    PackageName = "Photos.mfcpkg",
                    PackageSize = 1234,
                    PackageCreatedAt = T0.AddDays(-1),
                    StartedAt = T0,
                    FinishedAt = T0.AddMinutes(1),
                    Summary = summary ?? new PackageImportSummary(),
                    BackupFileName = HasBackup ? "backup.db" : null,
                },
                items ?? [],
                matches ?? [],
                conflicts ?? []),
            Token);

    /// <summary>Opens the page and loads the tab that it starts on.</summary>
    public async Task<ImportReportViewModel> OpenAsync()
    {
        await Page.ActivateAsync();

        // The page starts its loads and doesn't await them. One more, awaited, replaces them all, so none of them
        // swaps the rows while a test uses them.
        ReportTabViewModel[] tabs = [Page.Matched, Page.Review, Page.Unmatched, Page.Conflicts];
        await tabs[Page.SelectedTab].LoadAsync();
        return Page;
    }

    /// <summary>Holds the answer of the next count of the report's items that <paramref name="which"/> picks.</summary>
    public Hold HoldCount(Func<PackageImportItemFilter, bool> which) => Session.Count = new Hold(argument => argument is PackageImportItemFilter filter && which(filter));

    public static PackageImportItem Item(int number, PackageMatchOutcome outcome, PackageMatchKind kind = PackageMatchKind.None, int? similarity = null) => new()
    {
        PackageItemId = new Guid(number, 0, 0, new byte[8]),
        FolderLabel = "Photos",
        RelativePath = $"2024/IMG_{number:D4}.jpg",
        MediaType = MediaType.Image,
        SizeBytes = 1000,
        FileCreatedAt = T0,
        FileModifiedAt = T0.AddSeconds(-number),
        Outcome = outcome,
        Kind = kind,
        Similarity = similarity,
    };

    public static PackageImportMatch Match(PackageImportItem item, MediaItem target, int rank = 0) => new()
    {
        PackageItemId = item.PackageItemId,
        ItemId = target.Id,
        Rank = rank,
        Similarity = item.Similarity,
    };

    /// <summary>A report of items to review: each with one match, most similar first in the order given.</summary>
    public async Task<(IReadOnlyList<PackageImportItem> Package, IReadOnlyList<MediaItem> Targets)> ReviewReportAsync(int count)
    {
        var targets = await AddItemsAsync(count);
        var package = Enumerable.Range(0, count)
            .Select(index => Item(index + 1, PackageMatchOutcome.NeedsReview, PackageMatchKind.LookAlike, Math.Max(1, 99 - index)))
            .ToList();
        await ReplaceAsync(package, [.. package.Select((item, index) => Match(item, targets[index]))]);
        return (package, targets);
    }

    public static async Task WaitForRowsAsync(ReportTabViewModel tab, int count) =>
        await TestWait.UntilAsync(() => tab.Rows.Count == count, () => $"{count} rows; {tab.Rows.Count} shown");

    public async ValueTask DisposeAsync()
    {
        page?.Deactivate();
        await App.DisposeAsync();
    }

    /// <summary>Records what the page asks to change; everything else goes to the real handlers.</summary>
    private sealed class BedClock(ImportReportTestBed bed) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => bed.Now;
    }

    internal sealed class RecordingSender(ISender inner) : ForwardingSender(inner)
    {
        public List<object> Commands { get; } = [];

        /// <summary>Gets or sets a hold on the answer of the next query it picks.</summary>
        public Hold? Query { get; set; }

        /// <summary>Gets or sets what a resolve command answers.</summary>
        public Func<object, PackageResolveResult> Resolve { get; set; } = _ => new PackageResolveResult(PackageResolveOutcome.Done);

        /// <summary>Gets or sets how a merge runs, instead of <see cref="Resolve"/>.</summary>
        public Func<MergePackageMatchesCommand, CancellationToken, Task<PackageResolveResult>>? Merge { get; set; }

        /// <summary>Gets or sets what the undo command answers.</summary>
        public Func<UndoPackageImportResult> Undo { get; set; } = () => new UndoPackageImportResult(UndoImportOutcome.Done);

        public Exception? DetailsFailure { get; set; }

        public PackageResolveOutcome DetailsOutcome { get; set; } = PackageResolveOutcome.Done;

        public Dictionary<Guid, Infrastructure.Abstractions.LibraryPackages.PackageItemDetails> Details { get; } = [];

        public override Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            switch (request)
            {
                case MergePackageMatchesCommand merge when Merge is { } run:
                    Commands.Add(request);
                    return (Task<TResponse>)(object)run(merge, cancellationToken);

                case MergePackageMatchesCommand or DecidePackageMatchesCommand or ResolvePackageConflictsCommand:
                    Commands.Add(request);
                    try
                    {
                        return Task.FromResult((TResponse)(object)Resolve(request));
                    }
                    catch (IOException exception)
                    {
                        return Task.FromException<TResponse>(exception);
                    }

                case UndoPackageImportCommand:
                    Commands.Add(request);
                    return Task.FromResult((TResponse)(object)Undo());

                case GetPackageReviewDetailsQuery when DetailsFailure is { } failure:
                    return Task.FromException<TResponse>(failure);

                case GetPackageReviewDetailsQuery:
                    return Task.FromResult((TResponse)(object)new PackageReviewDetails(DetailsOutcome, Details));
                default:
                    var answer = base.Send(request, cancellationToken);
                    return Query?.Takes(request) == true ? Query.After(answer) : answer;
            }
        }
    }

    /// <summary>One answer that waits for the test: <see cref="Reached"/> when it's asked, given after <see cref="Release"/>.</summary>
    internal sealed class Hold(Func<object, bool> which)
    {
        private readonly TaskCompletionSource reached = new();
        private readonly TaskCompletionSource released = new();
        private bool taken;

        public bool Taken => taken;

        public Task Reached => reached.Task;

        public void Release() => released.SetResult();

        public bool Takes(object request)
        {
            if (taken || !which(request))
            {
                return false;
            }

            taken = true;
            return true;
        }

        public async Task<T> After<T>(Task<T> answer)
        {
            var result = await answer;
            reached.SetResult();
            await released.Task;
            return result;
        }
    }

    // The open library, with the report's counts holdable.
    private sealed class HeldSession(ILibrarySession inner) : ILibrarySession
    {
        public event EventHandler? CurrentChanged
        {
            add => inner.CurrentChanged += value;
            remove => inner.CurrentChanged -= value;
        }

        public Hold? Count { get; set; }

        public IOpenLibrary? Current
        {
            get
            {
                if (Count is null || inner.Current is not { } library)
                {
                    return inner.Current;
                }

                var store = DispatchProxy.Create<IPackageImportReportStore, Forwarding>();
                ((Forwarding)(object)store).Call = (method, args) =>
                {
                    var answer = method.Invoke(library.ImportReport, args);
                    return method.Name == nameof(IPackageImportReportStore.CountItemsAsync) && Count.Takes(args![0]!)
                        ? Count.After((Task<int>)answer!)
                        : answer;
                };
                var held = DispatchProxy.Create<IOpenLibrary, Forwarding>();
                ((Forwarding)(object)held).Call = (method, args) =>
                    method.Name == "get_" + nameof(IOpenLibrary.ImportReport) ? store : method.Invoke(library, args);
                return held;
            }
        }

        public Task SetCurrentAsync(IOpenLibrary? library) => inner.SetCurrentAsync(library);
    }

    public class Forwarding : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Call { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Call(targetMethod!, args);
    }

    internal sealed class RecordingLibraryView : IImportReportLibrary
    {
        public List<Id<MediaItem>> Opened { get; } = [];

        public List<Id<MediaItem>> Shown { get; } = [];

        public List<IReadOnlyList<Id<MediaItem>>> Selected { get; } = [];

        public int Closed { get; private set; }

        public Task<bool> OpenAsync(Id<MediaItem> itemId)
        {
            Opened.Add(itemId);
            return Task.FromResult(true);
        }

        public Task<bool> ShowAsync(Id<MediaItem> itemId)
        {
            Shown.Add(itemId);
            return Task.FromResult(true);
        }

        public Task<int> SelectAsync(IReadOnlyList<Id<MediaItem>> itemIds)
        {
            Selected.Add(itemIds);
            return Task.FromResult(itemIds.Count);
        }

        public void Close() => Closed++;
    }

    internal sealed class RecordingDialogs : IAnalysisDialogs
    {
        public bool Answer { get; set; } = true;

        public List<string> Questions { get; } = [];

        public Task<bool> ConfirmAsync(string message, string confirmLabel, string cancelLabel)
        {
            Questions.Add(message);
            return Task.FromResult(Answer);
        }

        public Task<(bool Confirmed, bool Staged)> ConfirmStageableAsync(string message, string confirmLabel, string cancelLabel) =>
            throw new NotSupportedException();

        public Task<LongVideoAnswer> ConfirmLongVideosAsync(LongVideoPrompt prompt) => throw new NotSupportedException();

        public Task ShowAsync(string message) => throw new NotSupportedException();
    }
}
