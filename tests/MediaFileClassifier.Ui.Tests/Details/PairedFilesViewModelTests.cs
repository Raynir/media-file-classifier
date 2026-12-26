using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.UseCases.Pairs.GetPairedFiles;

namespace MediaFileClassifier.Ui.Tests.Details;

/// <summary>
/// Tests for the paired RAW files section of the details panel (MFC-675).
/// </summary>
public sealed class PairedFilesViewModelTests
{
    private static readonly Id<MediaItem> Jpeg = Id<MediaItem>.New();

    [Fact]
    public async Task Load_OfAnItemWithAPair_ListsNameAndSize_AndSaysWhenTheFileIsMissing()
    {
        var sender = new PairSender { Files = [new(Id<MediaItem>.New(), "IMG_1.CR3", 2048, false), new(Id<MediaItem>.New(), "IMG_1.DNG", 1024, true)] };
        var section = new PairedFilesViewModel(sender, TestLocalizer.EnUs(), new FakePlatformServices());

        await section.LoadAsync(Jpeg);

        Assert.True(section.HasFiles);
        Assert.Equal("Paired RAW files", section.Header);
        Assert.Equal(["IMG_1.CR3", "IMG_1.DNG"], section.Files.Select(file => file.Name));
        Assert.Equal(Format.FileSize(2048), section.Files[0].Detail);
        Assert.Equal($"{Format.FileSize(1024)} · Missing", section.Files[1].Detail);
        Assert.False(section.Files[1].ShowInFolderCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Load_WithoutAPairOrWithoutAnItem_ShowsNothing(bool hasItem)
    {
        var sender = new PairSender { Files = hasItem ? [] : [new(Id<MediaItem>.New(), "IMG_1.CR3", 1, false)] };
        var section = new PairedFilesViewModel(sender, TestLocalizer.EnUs());

        await section.LoadAsync(hasItem ? Jpeg : null);

        Assert.False(section.HasFiles);
    }

    [Fact]
    public async Task Load_OvertakenByANewerOne_KeepsTheNewerFiles()
    {
        var older = new TaskCompletionSource<IReadOnlyList<PairedFile>>();
        var sender = new PairSender { Files = [new(Id<MediaItem>.New(), "NEW.CR3", 1, false)], Held = older };
        var section = new PairedFilesViewModel(sender, TestLocalizer.EnUs());

        var first = section.LoadAsync(Jpeg);
        await section.LoadAsync(Jpeg);
        older.SetResult([new(Id<MediaItem>.New(), "OLD.CR3", 1, false)]);
        await first;

        Assert.Equal("NEW.CR3", Assert.Single(section.Files).Name);
    }

    [Fact]
    public async Task Load_OfAnotherItem_DropsThePreviousFilesBeforeTheAnswer()
    {
        var sender = new PairSender { Files = [new(Id<MediaItem>.New(), "IMG_1.CR3", 1, false)] };
        var section = new PairedFilesViewModel(sender, TestLocalizer.EnUs());
        await section.LoadAsync(Jpeg);

        var held = new TaskCompletionSource<IReadOnlyList<PairedFile>>();
        sender.Held = held;
        var next = section.LoadAsync(Id<MediaItem>.New());

        Assert.False(section.HasFiles);
        held.SetResult([]);
        await next;
    }

    private sealed class PairSender : FakeSender
    {
        public IReadOnlyList<PairedFile> Files { get; init; } = [];

        // Answers the first query only when the test says so.
        public TaskCompletionSource<IReadOnlyList<PairedFile>>? Held { get; set; }

        public override Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is GetPairedFilesQuery && Held is { } held)
            {
                Held = null;
                return (Task<TResponse>)(object)held.Task;
            }

            return base.Send(request, cancellationToken);
        }

        protected override object? Handle(object request) => request switch
        {
            GetPairedFilesQuery => Files,
            GetItemLocationsQuery => (IReadOnlyList<ItemLocation>)[],
            _ => throw new NotSupportedException(request.GetType().Name),
        };
    }
}
