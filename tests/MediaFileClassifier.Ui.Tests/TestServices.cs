#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Infrastructure;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.DataAccess;
using MediaFileClassifier.Infrastructure.Files;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Media;
using MediaFileClassifier.Infrastructure.Media.Formats;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaFileClassifier.Ui.Tests;

/// <summary>
/// The real container of the desktop head over a temporary folder: real library storage, with the platform
/// services, capability gate and (unless <c>fullStack</c>) the thumbnail cache faked. This is the one place that
/// lists the modules, so a new module is added here and nowhere else (docs/testing.md).
/// </summary>
internal sealed class TestServices : IAsyncDisposable
{
    private readonly TemporaryFolder folder = new();

    private TestServices(bool fullStack, Action<IServiceCollection>? configure)
    {
        Platform = new FakePlatformServices(new AppPaths(folder.Combine("app")));
        var collection = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IAppPaths>(Platform.Paths)
            .AddSingleton<IPlatformServices>(Platform)
            .AddSingleton<ICapabilityGate>(new FakeCapabilityGate())
            .AddSingleton<IMediaFileSource, FileSystemMediaFileSource>();
        if (!fullStack)
        {
            collection.AddSingleton<IThumbnailCache, NoThumbnails>();

            // The folder watchers (E04) read it; with no handlers nothing is a candidate.
            collection.AddSingleton<IMediaFormatRegistry>(new MediaFormatRegistry([]));
        }

        collection
            .AddInfrastructure()
            .AddDataAccess();
        if (fullStack)
        {
            collection

                // The setup wizard probes LM Studio (1234) and Ollama (11434) when it opens. The real endpoint service
                // keeps its logic but gets an HTTP client that refuses every connection, so no UI test touches the
                // loopback ports. A test that wants a server replaces IAiEndpointService or IHttpClientFactory.
                .AddSingleton(new HttpClient(new RefusingHandler()))
                .AddJobs()
                .AddMedia()
                .AddAi()
                .AddSingleton<IJobProgress>(new FakeJobProgress())

                // The model offer and the setup wizard ask for the execution provider (E19-S03-T04); the real one loads
                // the native ONNX runtime, which crashed the test host on exit.
                .AddSingleton<MediaFileClassifier.Infrastructure.Abstractions.Hardware.IExecutionProviderStatus>(new CpuOnlyProviderStatus());
        }

        configure?.Invoke(collection);

        // The search filters (reached through the collection header) read the analysis providers; an empty registry is enough unless a test adds its own.
        collection.TryAddSingleton<IAiProviderRegistry>(new AiProviderRegistry([], TimeProvider.System));
        Services = collection
            .AddUseCases()
            .AddUi()
            .BuildServiceProvider();
        UiTimerLeakCheckAttribute.ContainerBuilt(this);
    }

    /// <summary>
    /// Gets the temporary folder the container works in; libraries and media go below it.
    /// </summary>
    public string Root => folder.Path;

    /// <summary>
    /// Gets the platform services, whose folder picker answers with the folders the test queues.
    /// </summary>
    public FakePlatformServices Platform { get; }

    /// <summary>
    /// Gets the container.
    /// </summary>
    public ServiceProvider Services { get; }

    /// <summary>
    /// Builds the container.
    /// </summary>
    /// <param name="fullStack">
    /// <see langword="true"/> adds the job system, the media pipeline and the AI providers with the real thumbnail
    /// cache, as the desktop head composes them; <see langword="false"/> leaves them out and uses no thumbnails.
    /// </param>
    /// <param name="configure">Adds or overrides registrations before the use cases and the UI are added.</param>
    /// <returns>The container and its folder, disposed together.</returns>
    public static TestServices Build(bool fullStack = false, Action<IServiceCollection>? configure = null) => new(fullStack, configure);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var disposed = false;
        try
        {
            await Services.GetRequiredService<ILibrarySession>().SetCurrentAsync(null);
            await Services.DisposeAsync();
            disposed = true;
        }
        finally
        {
            folder.Dispose();

            // After the container stopped its view models' timers (MFC-1176); a failed disposal keeps its own error.
            UiTimerLeakCheckAttribute.CheckAfterContainer(this, check: disposed);
        }
    }

    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Connections are refused in UI tests.");
    }

    private sealed class CpuOnlyProviderStatus : MediaFileClassifier.Infrastructure.Abstractions.Hardware.IExecutionProviderStatus
    {
        public MediaFileClassifier.Infrastructure.Abstractions.Hardware.ExecutionProvider Detected => MediaFileClassifier.Infrastructure.Abstractions.Hardware.ExecutionProvider.Cpu;

        public MediaFileClassifier.Infrastructure.Abstractions.Hardware.GpuInfo? Gpu => null;

        public IReadOnlyList<MediaFileClassifier.Infrastructure.Abstractions.Hardware.ExecutionProviderAvailability> GetProviders() =>
            [new(MediaFileClassifier.Infrastructure.Abstractions.Hardware.ExecutionProvider.Cpu, null)];
    }
}
