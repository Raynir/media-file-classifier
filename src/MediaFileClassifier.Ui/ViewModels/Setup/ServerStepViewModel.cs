using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Ai.Endpoints;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// A local AI server the wizard found (D847): its name, address and models, and the model to describe with.
/// </summary>
public sealed partial class FoundServerViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FoundServerViewModel"/> class.
    /// </summary>
    /// <param name="name">The server's name, e.g. "LM Studio".</param>
    /// <param name="baseUrl">Its base URL, e.g. <c>http://127.0.0.1:1234/v1</c>.</param>
    /// <param name="models">The models it lists.</param>
    /// <param name="localizer">UI strings.</param>
    public FoundServerViewModel(string name, string baseUrl, IReadOnlyList<string> models, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        Name = name;
        BaseUrl = baseUrl;
        Models = models;
        SelectedModel = models.Count > 0 ? models[0] : null;
        Description = localizer.Format("Wizard_Server_Connected", name, baseUrl);
    }

    /// <summary>Gets the server's name, e.g. "LM Studio".</summary>
    public string Name { get; }

    /// <summary>Gets its base URL.</summary>
    public string BaseUrl { get; }

    /// <summary>Gets the line "LM Studio · http://127.0.0.1:1234/v1 · connected".</summary>
    public string Description { get; }

    /// <summary>Gets the models the server lists.</summary>
    public IReadOnlyList<string> Models { get; }

    /// <summary>
    /// Gets or sets the model to describe with; the first one at first, as Settings › Endpoints does.
    /// </summary>
    [ObservableProperty]
    public partial string? SelectedModel { get; set; }
}

/// <summary>
/// The local AI server step (D847): in the wizard only when LM Studio or Ollama answers on its default port on this
/// computer, through the connection test of Settings › Endpoints (E17-S02). Next saves the chosen server as an
/// endpoint, which then describes the media (E06-S04-T01); Skip, or unticking "Use it", adds nothing. A server that is
/// already an endpoint isn't offered again.
/// </summary>
public sealed partial class ServerStepViewModel : WizardStepViewModel
{
    /// <summary>
    /// The base URL of Ollama's OpenAI-compatible API on this computer.
    /// </summary>
    public const string OllamaBaseUrl = "http://127.0.0.1:11434/v1";

    private readonly ISender sender;
    private readonly ILogger logger;
    private readonly HashSet<string> saved = new(StringComparer.OrdinalIgnoreCase);
    private Task? detection;
    private FoundServerViewModel? used;

    /// <summary>
    /// Initializes a new instance of the <see cref="ServerStepViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="sender">Tests the servers and saves the endpoint.</param>
    /// <param name="logger">Logger.</param>
    public ServerStepViewModel(Localizer localizer, ISender sender, ILogger? logger = null)
        : base(WizardStepId.Server, localizer)
    {
        this.sender = sender;
        this.logger = logger ?? NullLogger.Instance;
        IsIncluded = false;
        UseServer = true;
    }

    /// <inheritdoc />
    public override string Title => Localizer.Format("Wizard_Server_Title", SelectedServer?.Name ?? Localizer.Get("Wizard_Step_Server"));

    /// <inheritdoc />
    public override string Intro => Localizer.Get("Wizard_Server_Intro");

    /// <inheritdoc />
    public override string? Result => used is null ? Localizer.Format("Wizard_Done_StepSkipped", Name) : Localizer.Format("Wizard_Done_Server", used.Name);

    /// <summary>
    /// Gets the servers found, LM Studio first.
    /// </summary>
    public ObservableCollection<FoundServerViewModel> Servers { get; } = [];

    /// <summary>
    /// Gets a value indicating whether more than one server was found, so each gets a card to choose from.
    /// </summary>
    public bool HasChoice => Servers.Count > 1;

    /// <summary>
    /// Gets or sets the server to use.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial FoundServerViewModel? SelectedServer { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the server describes the media; unticked equals Skip.
    /// </summary>
    [ObservableProperty]
    public partial bool UseServer { get; set; }

    /// <summary>
    /// Gets the detection, for tests.
    /// </summary>
    internal Task Detection => detection ?? Task.CompletedTask;

    /// <summary>
    /// Starts looking for local servers, once; the step joins the wizard if one answers (D847).
    /// </summary>
    public void Detect() => detection ??= DetectAsync();

    /// <inheritdoc />
    public override async Task<bool> ApplyAsync()
    {
        used = null;
        if (!UseServer || SelectedServer is not { SelectedModel: { } model } server)
        {
            return true;
        }

        // Saved once: going Back and Next again doesn't add it twice.
        if (saved.Contains(server.BaseUrl))
        {
            used = server;
            return true;
        }

        try
        {
            await sender.Send(new SaveAiEndpointCommand(new AiEndpointSettings(string.Empty, server.Name, server.BaseUrl, model), null));
            saved.Add(server.BaseUrl);
            used = server;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            LogSaveFailed(ex);
        }

        return true;
    }

    private async Task DetectAsync()
    {
        IReadOnlyList<AiEndpointSettings> existing;
        try
        {
            existing = await sender.Send(new ListAiEndpointsQuery());
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            LogDetectionFailed(ex);
            existing = [];
        }

        var lmStudio = TryAsync(new DetectLmStudioQuery());
        var ollama = TryAsync(new TestAiEndpointQuery(OllamaBaseUrl, null, false));
        Add("LM Studio", IAiEndpointService.LmStudioBaseUrl, await lmStudio, existing);
        Add("Ollama", OllamaBaseUrl, await ollama, existing);
        SelectedServer = Servers.FirstOrDefault();
        OnPropertyChanged(nameof(HasChoice));
        IsIncluded = Servers.Count > 0;
    }

    private async Task<EndpointTestResult?> TryAsync(IRequest<EndpointTestResult> query)
    {
        try
        {
            return await sender.Send(query);
        }
        catch (Exception ex)
        {
            // Detection never blocks the wizard: no server means no step.
            LogDetectionFailed(ex);
            return null;
        }
    }

    private void Add(string name, string baseUrl, EndpointTestResult? result, IReadOnlyList<AiEndpointSettings> existing)
    {
        if (result is { IsConnected: true, Models.Count: > 0 } && !existing.Any(endpoint => SamePort(endpoint.BaseUrl, baseUrl)))
        {
            Servers.Add(new FoundServerViewModel(name, baseUrl, result.Models, Localizer));
        }
    }

    // An endpoint on this computer at the same port is the same server, whether it says localhost or 127.0.0.1.
    private static bool SamePort(string configured, string found) =>
        Uri.TryCreate(configured, UriKind.Absolute, out var a) && Uri.TryCreate(found, UriKind.Absolute, out var b)
        && a.IsLoopback && b.IsLoopback && a.Port == b.Port;

    [LoggerMessage(Level = LogLevel.Information, Message = "The setup wizard couldn't look for local AI servers")]
    private partial void LogDetectionFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setup wizard couldn't save the local AI server")]
    private partial void LogSaveFailed(Exception exception);
}
