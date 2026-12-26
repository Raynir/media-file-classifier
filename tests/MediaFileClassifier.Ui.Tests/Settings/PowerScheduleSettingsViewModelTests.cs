using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.Theming;
using MediaFileClassifier.Ui.Tests.Processing;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.UseCases.Settings.SetSettingValue;
using MediatR;

namespace MediaFileClassifier.Ui.Tests.Settings;

/// <summary>
/// The "Power and schedule" group of the settings (E05-S06).
/// </summary>
public sealed class PowerScheduleSettingsViewModelTests : IDisposable
{
    private readonly InMemorySettingsStore store = new();
    private readonly FakeProcessingLimits limits = new();
    private readonly FakePowerStatus power = new();
    private readonly ProcessingLimitStatus status;

    public PowerScheduleSettingsViewModelTests()
    {
        status = new ProcessingLimitStatus(limits, clock: new ManualClock(), post: action => action());
    }

    public void Dispose() => status.Dispose();

    [Fact]
    public void Choices_AreSavedAtOnce_AndTheHelpFollows()
    {
        using var viewModel = Create();
        Assert.Equal("Slow down", viewModel.Battery!.Label);
        Assert.False(viewModel.ShowsInUseDetails);

        viewModel.InUse = viewModel.InUseOptions.Single(option => Equals(option.Value, ProcessingLevel.PauseAi));
        viewModel.Delay = viewModel.DelayOptions.Single(option => Equals(option.Value, FullSpeedDelay.TenMinutes));
        viewModel.ScheduleOn = true;

        Assert.Equal(ProcessingLevel.PauseAi, store.Get(ThrottlingSettings.WhileInUse));
        Assert.Equal(FullSpeedDelay.TenMinutes, store.Get(ThrottlingSettings.FullSpeedAfter));
        Assert.True(store.Get(ThrottlingSettings.ScheduleOn));
        Assert.True(viewModel.ShowsInUseDetails);
        Assert.Equal("AI waits. Imports and thumbnails go on, slower.", viewModel.InUseHelp);
    }

    [Fact]
    public void Ticks_TheLastOneCannotBeUnticked()
    {
        using var viewModel = Create();
        Assert.True(viewModel.CanChangeInput && viewModel.CanChangeFullScreen);
        Assert.Equal("without either", viewModel.WithoutText);

        viewModel.FullScreenCounts = false;

        Assert.False(viewModel.CanChangeInput);
        Assert.NotNull(viewModel.InputTip);
        Assert.True(viewModel.CanChangeFullScreen);
        Assert.Equal("without input", viewModel.WithoutText);
        Assert.False(store.Get(ThrottlingSettings.FullScreenCounts));
    }

    [Fact]
    public void Ticks_BothStoredOff_AreShownOn()
    {
        store.SetValue(ThrottlingSettings.InputCounts, false);
        store.SetValue(ThrottlingSettings.FullScreenCounts, false);

        using var viewModel = Create();

        Assert.True(viewModel.InputCounts && viewModel.FullScreenCounts);
    }

    [Fact]
    public void Times_EqualOnes_AreRefusedAndTheLastValidStay()
    {
        using var viewModel = Create();

        viewModel.From = new TimeOnly(7, 0);

        Assert.Equal("Choose two different times.", viewModel.TimeError);
        Assert.Equal(new TimeOnly(22, 0), store.Get(ThrottlingSettings.ScheduleFrom));

        // Changing the other time makes the typed pair valid, so both are saved.
        viewModel.To = new TimeOnly(9, 30);

        Assert.Null(viewModel.TimeError);
        Assert.Equal(new TimeOnly(7, 0), store.Get(ThrottlingSettings.ScheduleFrom));
        Assert.Equal(new TimeOnly(9, 30), store.Get(ThrottlingSettings.ScheduleTo));
        Assert.False(viewModel.ShowsNextDay);
    }

    [Fact]
    public void Times_EqualOnes_SurviveOtherChanges_UntilAReset()
    {
        using var viewModel = Create();
        viewModel.From = new TimeOnly(7, 0);

        viewModel.ScheduleOn = true;
        store.SetValue(ThemeService.ThemeSetting, ThemeMode.Dark);

        Assert.Equal(new TimeOnly(7, 0), viewModel.From);
        Assert.NotNull(viewModel.TimeError);

        store.Reset([ThrottlingSettings.ScheduleOn]);

        Assert.Equal(new TimeOnly(22, 0), viewModel.From);
        Assert.Null(viewModel.TimeError);
    }

    [Fact]
    public void Times_ToBeforeFrom_EndsTheNextDay()
    {
        using var viewModel = Create();

        Assert.True(viewModel.ShowsNextDay);
        Assert.Equal("Ends the next day. Imports and thumbnails always run.", viewModel.ScheduleNote);
    }

    [Fact]
    public void Reset_ReloadsTheGroup()
    {
        using var viewModel = Create();
        viewModel.Battery = viewModel.BatteryOptions[0];

        store.Reset([ThrottlingSettings.OnBattery]);

        Assert.Equal(ProcessingLevel.SlowDown, viewModel.Battery!.Value);
    }

    [Fact]
    public void Battery_IsHiddenWithoutOne()
    {
        power.HasBattery = false;

        using var viewModel = Create();

        Assert.False(viewModel.HasBattery);
    }

    [Fact]
    public void Now_FollowsTheLevel()
    {
        using var viewModel = Create();
        Assert.Equal("Now: full speed", viewModel.NowText);

        limits.Set(ProcessingLevel.SlowDown, ProcessingLimitReason.Battery);
        Assert.Equal("Now: slowed, on battery", viewModel.NowText);

        limits.IgnoreLimits();
        Assert.Equal("Now: ignoring these limits until the queue is empty", viewModel.NowText);
    }

    private PowerScheduleSettingsViewModel Create() =>
        new(store, new StoreSender(store), Localizer.Current, status, power: power, post: action => action());

    private sealed class StoreSender(ISettingsStore store) : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var command = Assert.IsType<SetSettingValueCommand>(request);
            store.SetValue(command.Setting, command.Value);
            return Task.FromResult<TResponse>(default!);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => Task.CompletedTask;

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => Task.FromResult<object?>(null);

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
