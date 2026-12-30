using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.About;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Diagnostics;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.Views;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Diagnostics;
using MediaFileClassifier.UseCases.Diagnostics.CollectDiagnostics;
using MediaFileClassifier.UseCases.Diagnostics.PrepareCrashReport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Tests.Diagnostics;

/// <summary>
/// Tests for Help › Copy diagnostics (E19-S08-T03, D854), the crash report's startup (E19-S08-T01) and the card's view.
/// </summary>
public sealed class DiagnosticsCommandsTests
{
    [Fact]
    public async Task CopyDiagnostics_CopiesTheReport_AndAlwaysSaysSo()
    {
        var bed = new Bed();

        await bed.Commands.CopyAsync();

        Assert.Equal("redacted diagnostics", bed.Clipboard.Text);
        Assert.Equal(AppVersion.Current.Text, bed.Sender.Query?.Version);
        var toast = Assert.Single(bed.Notifications.Raised);
        Assert.Equal(Localizer.Current.Get("Diagnostics_Copied"), toast.Message);
        Assert.True(toast.AlwaysShow);
    }

    [Fact]
    public async Task CopyDiagnostics_WhenCollectingFails_PointsToTheLogFolder()
    {
        var bed = new Bed();
        bed.Sender.Failure = new IOException("locked");

        await bed.Commands.CopyAsync();

        Assert.Null(bed.Clipboard.Text);
        var toast = Assert.Single(bed.Notifications.Raised);
        Assert.Equal((NotificationSeverity.Error, Localizer.Current.Get("Diagnostics_Failed")), (toast.Severity, toast.Message));
        Assert.Equal(ShellCommands.OpenLogFolder, toast.Action?.CommandId);
    }

    [Fact]
    public Task ShowAfter_WaitsForTheStartup_ThenShowsTheCard() => TestApp.RunAsync(async () =>
    {
        var sender = new DiagnosticsSender { Report = new CrashReport(DateTimeOffset.UnixEpoch, "1.6.0", new DiagnosticsReport("text", true), null) };
        var card = NewCard();
        var startup = new TaskCompletionSource();
        var presenter = new CrashReportPresenter(sender, card, Localizer.Current, NullLogger<CrashReportPresenter>.Instance);

        var shown = presenter.ShowAfterAsync(startup.Task);
        var openBeforeStartup = card.IsOpen || sender.Prepared;
        startup.SetResult();
        await shown;

        Assert.False(openBeforeStartup);
        Assert.True(card.IsOpen);
    });

    [Fact]
    public Task ShowAfter_WithNothingToReport_ShowsNoCard_EvenAfterAFailedStartup() => TestApp.RunAsync(async () =>
    {
        var sender = new DiagnosticsSender();
        var card = NewCard();
        var presenter = new CrashReportPresenter(sender, card, Localizer.Current, NullLogger<CrashReportPresenter>.Instance);

        await presenter.ShowAfterAsync(Task.FromException(new InvalidOperationException("library failed")));

        Assert.True(sender.Prepared);
        Assert.False(card.IsOpen);
    });

    [Fact]
    public Task HelpMenu_HasCopyDiagnostics_AfterOpenLogFolder_AndTheCardShowsTheExactText() => TestApp.RunAsync(() =>
    {
        using var services = new ServiceCollection()
            .AddSingleton<IAppPaths>(new FakeAppPaths())
            .AddSingleton<Infrastructure.Abstractions.Notifications.INotificationHistoryStore>(new MediaFileClassifier.Testing.Notifications.InMemoryNotificationHistoryStore())
            .AddSingleton<IFolderLauncher>(new FakeFolderLauncher())
            .AddSingleton<ICapabilityGate>(new FakeCapabilityGate())
            .AddSingleton<MediaFileClassifier.Infrastructure.Abstractions.Platform.IPlatformServices>(new FakePlatformServices())
            .AddSingleton<MediaFileClassifier.Infrastructure.Abstractions.Settings.ISettingsStore>(new MediaFileClassifier.Testing.Settings.InMemorySettingsStore())
            .AddSingleton<Infrastructure.Abstractions.Jobs.IJobProgress>(new FakeJobProgress())
            .AddSingleton<Infrastructure.Abstractions.Libraries.ILibrarySession>(new Browser.FakeBrowserSession(open: false))
            .AddUseCases()
            .AddSingleton<MediaFileClassifier.Infrastructure.Abstractions.Settings.ISettingsService>(new MediaFileClassifier.Ui.Tests.Shell.FakeSettingsService())
            .AddUi()
            .BuildServiceProvider();
        var viewModel = services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = viewModel, Width = 1280, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var help = viewModel.Menu.Groups.Single(group => group.Group == CommandGroups.Help).Items.OfType<AppCommand>().ToList();
            var copy = viewModel.Commands[DiagnosticsCommands.CopyDiagnostics];
            var view = window.GetVisualDescendants().OfType<CrashReportView>().Single();
            var hiddenAtFirst = !view.IsVisible;

            viewModel.CrashReport!.Show(new CrashReport(DateTimeOffset.UnixEpoch, "1.6.0", new DiagnosticsReport("line 1\nline 2", true), null));
            viewModel.CrashReport.ViewCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(help.IndexOf(viewModel.Commands[ShellCommands.OpenLogFolder]) + 1, help.IndexOf(copy));
            Assert.Equal(HelpOrder.CopyDiagnostics, copy.Order);
            Assert.True(hiddenAtFirst);
            Assert.True(view.IsVisible);
            Assert.Equal("line 1\nline 2", view.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "ReportBox").Text);
        }
        finally
        {
            window.Close();
        }
    });

    private static CrashReportViewModel NewCard()
        => new(Localizer.Current, new FakeTextClipboard(), new NoSaver(), new NoLinks(), new MediaFileClassifier.Testing.Timing.ManualClock());

    private sealed class Bed
    {
        public Bed() => Commands = new DiagnosticsCommands(Sender, Clipboard, Notifications, Localizer.Current, AppVersion.Current, NullLogger<DiagnosticsCommands>.Instance);

        public DiagnosticsSender Sender { get; } = new();

        public FakeTextClipboard Clipboard { get; } = new();

        public RecordingNotifications Notifications { get; } = new();

        public DiagnosticsCommands Commands { get; }
    }

    private sealed class DiagnosticsSender : FakeSender
    {
        public CollectDiagnosticsQuery? Query { get; private set; }

        public CrashReport? Report { get; init; }

        public bool Prepared { get; private set; }

        public Exception? Failure { get; set; }

        protected override object? Handle(object request)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            switch (request)
            {
                case CollectDiagnosticsQuery query:
                    Query = query;
                    return new DiagnosticsReport("redacted diagnostics", true);
                case PrepareCrashReportCommand:
                    Prepared = true;
                    return Report;
                default:
                    return base.Handle(request);
            }
        }
    }

    private sealed class RecordingNotifications : INotificationService
    {
        public List<Notification> Raised { get; } = [];

        public void Notify(Notification notification) => Raised.Add(notification);
    }

    private sealed class NoSaver : ITextFileSaver
    {
        public Task<SavedTextFile?> SaveAsync(string title, string suggestedName, string fileTypeName, string text) => Task.FromResult<SavedTextFile?>(null);
    }

    private sealed class NoLinks : ILinkLauncher
    {
        public Task<bool> OpenAsync(Uri address) => Task.FromResult(false);
    }
}
