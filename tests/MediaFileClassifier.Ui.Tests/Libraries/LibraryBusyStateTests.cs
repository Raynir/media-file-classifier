using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Libraries;

/// <summary>
/// The busy states while a library is created or opened (MFC-1161, MFC-1162): progress shows, inputs and a second
/// action are off, and the state clears on success and on failure.
/// </summary>
public sealed class LibraryBusyStateTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(fullStack: true);

    [Fact]
    public async Task Create_WhileRunning_IsBusyWithInputsAndCancelOff_ThenFinishes()
    {
        var gate = new GatedSender(app.Services.GetRequiredService<ISender>());
        var viewModel = NewCreateViewModel(gate);
        viewModel.Fields.Name = "Family";
        await viewModel.ValidateAsync();
        var closed = false;
        viewModel.CloseRequested += (_, _) => closed = true;

        var create = viewModel.CreateCommand.ExecuteAsync(null);
        await gate.Started.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsCreating);
        Assert.False(viewModel.IsEditable);
        Assert.False(viewModel.CreateCommand.CanExecute(null));
        Assert.False(viewModel.CloseCommand.CanExecute(null));
        Assert.False(viewModel.Fields.BrowseCommand.CanExecute(null));
        viewModel.CloseCommand.Execute(null);
        Assert.False(closed);

        gate.Release();
        await create;

        Assert.False(viewModel.IsCreating);
        Assert.True(viewModel.IsFoldersStep, viewModel.Fields.Error);
        Assert.True(viewModel.CloseCommand.CanExecute(null));
    }

    [Fact]
    public async Task Create_Failing_ShowsTheErrorAndGivesTheDialogBack()
    {
        var gate = new GatedSender(app.Services.GetRequiredService<ISender>());
        var viewModel = NewCreateViewModel(gate);
        viewModel.Fields.Name = "Family";
        await viewModel.ValidateAsync();
        Directory.CreateDirectory(Path.Combine(app.Root, "Family.mfc", "thumbnails"));

        var create = viewModel.CreateCommand.ExecuteAsync(null);
        await gate.Started.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsCreating);
        gate.Release();
        await create;

        Assert.False(viewModel.IsCreating);
        Assert.False(viewModel.IsFoldersStep);
        Assert.NotNull(viewModel.Fields.Error);
        Assert.True(viewModel.CloseCommand.CanExecute(null));
        Assert.True(viewModel.Fields.BrowseCommand.CanExecute(null));
    }

    [Fact]
    public async Task Open_WhileRunning_IsOpeningAndASecondOpenIsIgnored_ThenClears()
    {
        var gate = new GatedSender(app.Services.GetRequiredService<ISender>());
        var opener = new LibraryOpener(gate, app.Platform, app.Services.GetRequiredService<Localizer>());
        var welcome = new WelcomeViewModel(app.Services.GetRequiredService<LibraryDialogs>(), opener, gate, app.Services.GetRequiredService<Localizer>());
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), TestContext.Current.CancellationToken);
        await app.Services.GetRequiredService<ILibrarySession>().SetCurrentAsync(null);
        var path = Path.Combine(app.Root, "Family.mfc");

        var first = opener.OpenAsync(path);
        await gate.Started.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(opener.IsOpening);
        Assert.True(welcome.IsOpening);
        Assert.False(welcome.IsIdle);
        app.Platform.Folders.Enqueue(new FolderHandle(path, "Family.mfc"));
        await opener.PickAndOpenAsync();
        await opener.OpenAsync(path);
        Assert.Equal(1, gate.OpenCount);
        Assert.Single(app.Platform.Folders);

        gate.Release();
        await first;

        Assert.False(opener.IsOpening);
        Assert.False(welcome.IsOpening);
        Assert.Equal(path, app.Services.GetRequiredService<ILibrarySession>().Current?.Layout.RootDirectory);
    }

    [Fact]
    public async Task Open_Failing_ClearsTheBusyStateAndKeepsTheErrorMessage()
    {
        var gate = new GatedSender(app.Services.GetRequiredService<ISender>());
        var opener = new LibraryOpener(gate, app.Platform, app.Services.GetRequiredService<Localizer>());
        string? failure = null;
        opener.Failed += (_, message) => failure = message;
        var missing = Path.Combine(app.Root, "Gone.mfc");

        var open = opener.OpenAsync(missing);
        await gate.Started.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(opener.IsOpening);
        gate.Release();
        await open;

        Assert.False(opener.IsOpening);
        Assert.Equal("Gone couldn't be opened. The library folder or its database is missing.", failure);
    }

    [Fact]
    public async Task Open_FailingOverAnOpenLibrary_ShowsTheOpeningMessageThenReturnsTheOldView()
    {
        await TestApp.RunAsync(async () =>
        {
            var services = app.Services;
            var gate = new GatedSender(services.GetRequiredService<ISender>());
            var regions = services.GetRequiredService<ShellRegions>();
            var opener = new LibraryOpener(gate, app.Platform, services.GetRequiredService<Localizer>());
            var welcome = new WelcomeViewModel(services.GetRequiredService<LibraryDialogs>(), opener, gate, services.GetRequiredService<Localizer>());
            var session = services.GetRequiredService<ILibrarySession>();
            _ = new LibraryShell(session, regions, welcome, opener, () => services.GetRequiredService<ThumbnailGridViewModel>());
            var library = await services.GetRequiredService<ILibraryStore>().CreateAsync(app.Root, "Family", TestContext.Current.CancellationToken);
            await session.SetCurrentAsync(library);
            await TestWait.UntilAsync(() => regions.Browser is ThumbnailGridViewModel, () => "the grid shows");
            var grid = regions.Browser;

            var open = opener.OpenAsync(Path.Combine(app.Root, "Gone.mfc"));
            await gate.Started.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.Same(welcome, regions.Browser);
            Assert.True(welcome.IsOpening);

            gate.Release();
            await open;

            Assert.Same(grid, regions.Browser);
            Assert.False(welcome.IsOpening);
            Assert.NotNull(welcome.Message);
        });
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private CreateLibraryViewModel NewCreateViewModel(ISender sender) => new(
        sender,
        app.Platform,
        new FixedLocations(app.Root),
        app.Services.GetRequiredService<Localizer>());

    private sealed class FixedLocations(string parent) : ILibraryLocations
    {
        public string DefaultParentDirectory => parent;

        public LibraryLocationInfo Inspect(string parentDirectory, string libraryName) => new(true, null, false, false);

        public bool IsAvailable(string libraryDirectory) => true;
    }

    // Holds the first create or open command until released.
    private sealed class GatedSender(ISender inner) : ForwardingSender(inner)
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => started.Task;

        public int OpenCount { get; private set; }

        public void Release() => release.TrySetResult();

        public override async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is OpenLibraryCommand)
            {
                OpenCount++;
            }

            if (request is CreateLibraryCommand or OpenLibraryCommand)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }

            return await base.Send(request, cancellationToken);
        }
    }
}
