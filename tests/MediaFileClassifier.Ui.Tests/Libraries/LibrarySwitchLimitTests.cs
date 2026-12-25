using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Libraries;

public sealed class LibrarySwitchLimitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task SwitchingWhileALimitApplies_NeverShowsFullSpeed() => TestApp.RunAsync(async () =>
    {
        var power = new FakePowerStatus();
        power.Set(PowerSource.Battery);
        await using var app = TestServices.Build(fullStack: true, configure: services => services.AddSingleton<IPowerStatus>(power));
        app.Services.GetRequiredService<ISettingsStore>().SetValue(ThrottlingSettings.OnBattery, ProcessingLevel.PauseAi);
        var sender = app.Services.GetRequiredService<ISender>();
        await sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        await sender.Send(new CreateLibraryCommand("Archive", app.Root), Token);
        var status = app.Services.GetRequiredService<ProcessingLimitStatus>();
        await TestWait.UntilAsync(
            () =>
            {
                Dispatcher.UIThread.RunJobs();
                status.Refresh();
                return status.IsAiHeld;
            },
            () => "the limit didn't apply");
        var seen = new List<ProcessingLevel>();
        status.Changed += (_, _) => seen.Add(status.State.Level);

        var jobs = app.Services.GetRequiredService<IJobSystem>();
        var left = jobs.Current;
        var opener = app.Services.GetRequiredService<LibraryOpener>();
        var result = await opener.OpenAsync(Path.Combine(app.Root, "Family.mfc"));
        Dispatcher.UIThread.RunJobs();
        status.Refresh();

        Assert.True(result is { Succeeded: true });
        // The held-analysis toast's Run now compares schedulers, so it must not reach the library that was left.
        Assert.NotSame(left, jobs.Current);
        Assert.DoesNotContain(ProcessingLevel.FullSpeed, seen);
        Assert.True(status.IsAiHeld);
    });
}
