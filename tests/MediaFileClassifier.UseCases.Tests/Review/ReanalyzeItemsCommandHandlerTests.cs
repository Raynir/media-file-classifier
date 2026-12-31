using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Review.ReanalyzeItems;

namespace MediaFileClassifier.UseCases.Tests.Review;

/// <summary>
/// "Re-analyze" from review with long videos (MFC-1246, D1386).
/// </summary>
public sealed class ReanalyzeItemsCommandHandlerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReduceLongVideos_LimitsOnlyTheLongOnes(bool reduce)
    {
        var longVideo = Id<MediaItem>.New();
        var other = Id<MediaItem>.New();
        var sender = new Sender(longVideo);

        await new ReanalyzeItemsCommandHandler(sender).Handle(
            new ReanalyzeItemsCommand([longVideo, other]) { ReduceLongVideos = reduce }, TestContext.Current.CancellationToken);

        var limits = sender.Queued!.ItemMaxFrames;
        Assert.Equal(reduce ? [longVideo] : null, limits?.Keys);
        Assert.Equal(reduce ? 16 : null, limits?[longVideo]);
    }

    private sealed class Sender(Id<MediaItem> longVideo) : FakeSender
    {
        public AnalyzeItemsCommand? Queued { get; private set; }

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case ResolveAnalysisScopeQuery:
                    return new AnalysisScopeItems([longVideo], 0, 1, 720)
                    {
                        LongVideos = [new LongVideo(longVideo, "film.mp4", TimeSpan.FromHours(1), 720)],
                    };
                case AnalyzeItemsCommand command:
                    Queued = command;
                    return (Id<ProcessingJob>?)Id<ProcessingJob>.New();
                default:
                    return null;
            }
        }
    }
}
