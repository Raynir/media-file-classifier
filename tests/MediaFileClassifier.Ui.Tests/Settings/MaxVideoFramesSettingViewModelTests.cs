using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Settings.SetSettingValue;
using MediatR;

namespace MediaFileClassifier.Ui.Tests.Settings;

/// <summary>
/// "Most frames per video" (MFC-1246).
/// </summary>
public sealed class MaxVideoFramesSettingViewModelTests
{
    private readonly InMemorySettingsStore store = new();

    [Fact]
    public void Default_Is16_WithoutNotes()
    {
        var viewModel = Create();

        Assert.Equal(16, viewModel.Number);
        Assert.False(viewModel.NoLimit);
        Assert.False(viewModel.ShowsNote);
        Assert.False(viewModel.ShowsWarning);
    }

    [Theory]
    [InlineData(64, false, null)]
    [InlineData(65, true, "about 20 s to read 65 frames")]
    [InlineData(256, true, "about 1 min to read 256 frames")]
    public void Number_IsSaved_AndLongLimitsSayHowLongReadingTakes(int frames, bool shown, string? expected)
    {
        var viewModel = Create();

        viewModel.Number = frames;

        Assert.Equal(frames, store.Get(KeyframeSettings.MaxVideoFrames));
        Assert.Equal(shown, viewModel.ShowsNote);
        if (expected is not null)
        {
            Assert.Contains(expected, viewModel.Note, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(257)]
    [InlineData(0)]
    [InlineData(null)]
    public void Number_OutsideTheRange_IsRejected_AndTheOldValueStays(int? frames)
    {
        var viewModel = Create();
        viewModel.Number = 32;

        viewModel.Number = frames;

        Assert.Equal("Enter a number from 4 to 256.", viewModel.Error);
        Assert.Equal(32, store.Get(KeyframeSettings.MaxVideoFrames));
    }

    [Fact]
    public void NoLimit_SavesZero_Warns_AndKeepsTheNumberForLater()
    {
        var viewModel = Create();
        viewModel.Number = 100;

        viewModel.NoLimit = true;

        Assert.Equal(KeyframeSettings.NoVideoFrameLimit, store.Get(KeyframeSettings.MaxVideoFrames));
        Assert.False(viewModel.HasLimit);
        Assert.False(viewModel.ShowsNote);
        Assert.Equal(100, viewModel.Number);
        Assert.Contains($"at least {Format.Number(1440)} frames, about 7 min", viewModel.Warning, StringComparison.Ordinal);

        viewModel.NoLimit = false;

        Assert.Equal(100, store.Get(KeyframeSettings.MaxVideoFrames));
        Assert.True(viewModel.ShowsNote);
    }

    [Fact]
    public void AResetOfTheSetting_IsShown()
    {
        var viewModel = Create();
        viewModel.NoLimit = true;

        store.Reset([KeyframeSettings.MaxVideoFrames]);

        Assert.False(viewModel.NoLimit);
        Assert.Equal(16, viewModel.Number);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "1 video may get more frames.")]
    [InlineData(212, "212 videos may get more frames.")]
    public async Task VideosThatMayGetMoreFrames_AreCounted(int count, string? expected)
    {
        var sender = new StoreSender(store) { Found = [.. Enumerable.Range(0, count).Select(_ => Id<MediaItem>.New())] };
        var viewModel = new MaxVideoFramesSettingViewModel(store, sender, Localizer.Current);

        await viewModel.RefreshMoreFramesAsync();

        Assert.Equal(expected, viewModel.MoreFramesText);
        Assert.Equal(count > 0, viewModel.ShowsMoreFrames);
    }

    private MaxVideoFramesSettingViewModel Create() => new(store, new StoreSender(store), Localizer.Current);

    private sealed class StoreSender(ISettingsStore store) : ISender
    {
        public IReadOnlyList<Id<MediaItem>> Found { get; set; } = [];

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is GetVideosWithMoreFramesQuery)
            {
                return Task.FromResult((TResponse)(object)Found);
            }

            var command = Assert.IsType<SetSettingValueCommand>(request);
            store.SetValue(command.Setting, command.Value);
            return Task.FromResult<TResponse>(default!);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => Task.CompletedTask;

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => Task.FromResult<object?>(null);

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
