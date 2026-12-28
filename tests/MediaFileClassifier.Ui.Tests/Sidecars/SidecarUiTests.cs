using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Sidecars;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Sidecars;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Sidecars;

/// <summary>
/// The sidecar picker of a folder and the notices about sidecars that couldn't be written (E07-S10-T03).
/// </summary>
public sealed class SidecarUiTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task FoldersDialog_PickingAMode_StoresIt_AndShowsItAgain()
    {
        var (library, _) = await CreateAsync();
        var viewModel = app.Services.GetRequiredService<IndexedFoldersViewModel>();
        await viewModel.OpenAsync();
        var row = Assert.Single(viewModel.Folders);
        Assert.Equal((SidecarMode.SameAsLibrary, "Same as library"), (row.SelectedSidecarMode!.Mode, row.SelectedSidecarMode.Label));

        row.SelectedSidecarMode = row.SidecarOptions.Single(option => option.Mode == SidecarMode.On);
        await TestWait.UntilAsync(() => library.Library.Settings.GetSidecarFolder(row.Folder.Id).Mode == SidecarMode.On, () => $"the mode wasn't stored: {viewModel.Message}", TimeSpan.FromSeconds(5));

        var reopened = app.Services.GetRequiredService<IndexedFoldersViewModel>();
        await reopened.OpenAsync();
        Assert.Equal(SidecarMode.On, Assert.Single(reopened.Folders).SelectedSidecarMode!.Mode);
    }

    [Fact]
    public async Task Problems_AreToldOncePerFolderAndProblem()
    {
        var (library, folder) = await CreateAsync();
        var notifications = new FakeNotifications();
        var notifier = new SidecarProblemNotifier(notifications, TestLocalizer.EnUs());
        var readOnly = new SidecarTally(folder) { Written = 3, ReadOnly = 2 };

        await notifier.Handle(new SidecarsSynchronized(library, [new SidecarTally(folder) { Written = 5 }]), Token);
        Assert.Empty(notifications.Raised);

        await notifier.Handle(new SidecarsSynchronized(library, [readOnly]), Token);
        await notifier.Handle(new SidecarsSynchronized(library, [readOnly with { Damaged = 1 }]), Token);
        await notifier.Handle(new SidecarsSynchronized(library, [new SidecarTally(folder) { IsDiskFull = true }]), Token);

        Assert.Equal(3, notifications.Raised.Count);
        Assert.Contains("read-only", notifications.Raised[0].Message, StringComparison.Ordinal);
        Assert.Contains("damaged", notifications.Raised[1].Message, StringComparison.Ordinal);
        Assert.Contains("full", notifications.Raised[2].Message, StringComparison.Ordinal);
    }

    private async Task<(IOpenLibrary Library, IndexedFolder Folder)> CreateAsync()
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), Token);
        var photos = Directory.CreateDirectory(Path.Combine(app.Root, "photos")).FullName;
        var library = app.Services.GetRequiredService<ILibrarySession>().Current!;
        var folder = IndexedFolder.Create(library.Library.Id, photos, photos, DateTimeOffset.UnixEpoch);
        await library.Folders.AddAsync(folder, Token);
        return (library, folder);
    }

    private sealed class FakeNotifications : INotificationService
    {
        public List<Notification> Raised { get; } = [];

        public void Notify(Notification notification) => Raised.Add(notification);
    }
}
