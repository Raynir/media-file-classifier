using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.AI.Transcription;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.Testing.Hardware;
using MediaFileClassifier.Testing.Settings;

namespace MediaFileClassifier.Infrastructure.Tests.AI.Transcription;

/// <summary>
/// Tests for <see cref="SpeechModelSelection"/> (E06-S09-T05, D891): which installed Whisper size is in use.
/// </summary>
public sealed class SpeechModelSelectionTests
{
    private readonly InMemoryModelStore store = new();
    private readonly InMemorySettingsStore settings = new();

    [Fact]
    public void Resolve_NothingInstalled_IsNull()
    {
        using var selection = Create();

        Assert.Null(selection.Resolve());
        Assert.Equal(string.Empty, settings.Get(SpeechSettings.Model));
    }

    [Fact]
    public void Resolve_NothingChosenAndSeveralInstalled_ChoosesTheRecommendedSizeAndStoresIt()
    {
        Install("whisper-tiny");
        Install("whisper-small");
        using var selection = Create();

        var file = selection.Resolve();

        Assert.Equal("whisper-small", file?.Model.ModelName);
        Assert.Equal("whisper-small", settings.Get(SpeechSettings.Model));
        Assert.Equal(WhisperTranscriptionProvider.ProviderId, file?.Model.ProviderId);
        Assert.Equal("hash-whisper-small", file?.Model.FileHash);
        Assert.EndsWith("ggml-whisper-small.bin", file?.Path);
    }

    [Fact]
    public void Resolve_LittleMemory_RecommendsBase()
    {
        Install("whisper-base");
        Install("whisper-small");
        using var selection = Create(memoryBytes: 4L << 30);

        Assert.Equal("whisper-base", selection.Resolve()?.Model.ModelName);
    }

    [Fact]
    public void Resolve_NothingChosenAndOnlyLargeInstalled_ChoosesIt()
    {
        Install("whisper-large-v3");
        using var selection = Create();

        Assert.Equal("whisper-large-v3", selection.Resolve()?.Model.ModelName);
    }

    [Fact]
    public void Resolve_ChosenSizeIsInstalled_UsesIt()
    {
        Install("whisper-small");
        Install("whisper-medium");
        settings.SetValue(SpeechSettings.Model, "whisper-medium");
        using var selection = Create();

        Assert.Equal("whisper-medium", selection.Resolve()?.Model.ModelName);
    }

    [Fact]
    public void Resolve_ChosenSizeIsNotInstalled_IsNullAndDoesNotSwitch()
    {
        Install("whisper-small");
        settings.SetValue(SpeechSettings.Model, "whisper-medium");
        using var selection = Create();

        Assert.Null(selection.Resolve());
        Assert.Equal("whisper-medium", settings.Get(SpeechSettings.Model));
    }

    [Fact]
    public void Resolve_ChosenSizeIsNotInTheCatalogue_IsNull()
    {
        Install("whisper-small");
        settings.SetValue(SpeechSettings.Model, "whisper-giant");
        using var selection = Create();

        Assert.Null(selection.Resolve());
    }

    [Fact]
    public void Resolve_AfterTheSettingChanged_UsesTheNewSize()
    {
        Install("whisper-small");
        Install("whisper-medium");
        using var selection = Create();
        Assert.Equal("whisper-small", selection.Resolve()?.Model.ModelName);

        settings.SetValue(SpeechSettings.Model, "whisper-medium");

        Assert.Equal("whisper-medium", selection.Resolve()?.Model.ModelName);
    }

    [Fact]
    public void Resolve_AfterTheModelWasDeleted_IsNullAndNoOtherSizeTakesOver()
    {
        Install("whisper-small");
        Install("whisper-medium");
        settings.SetValue(SpeechSettings.Model, "whisper-small");
        using var selection = Create();
        Assert.NotNull(selection.Resolve());

        store.Installed.RemoveAll(model => model.ModelId == "whisper-small");
        store.RaiseModelsChanged();

        Assert.Null(selection.Resolve());
        Assert.Equal("whisper-small", settings.Get(SpeechSettings.Model));
    }

    [Fact]
    public void Resolve_AnInstallAfterTheFirstCall_IsFound()
    {
        using var selection = Create();
        Assert.Null(selection.Resolve());

        Install("whisper-base");
        store.RaiseModelsChanged();

        Assert.Equal("whisper-base", selection.Resolve()?.Model.ModelName);
    }

    private static ModelCatalogEntry Entry(string id) => new(
        id,
        "1.0",
        id,
        ModelPurpose.Transcription,
        "MIT",
        new Uri("https://example.com/license"),
        new Uri("https://example.com/source"),
        "standard",
        [new ModelTier("standard", "Standard", [new ModelCatalogFile("model", $"ggml-{id}.bin", new Uri("https://example.com/m.bin"), 10, new string('0', 64))])]);

    private SpeechModelSelection Create(long memoryBytes = 16L << 30) => new(
        new Catalog(),
        store,
        new Lazy<ISettingsStore>(settings),
        new FakeHardwareInfo(memoryBytes: memoryBytes));

    private void Install(string id) => store.Installed.Add(new InstalledModel(
        id,
        "1.0",
        "standard",
        id,
        "MIT",
        null,
        Path.Combine(Path.GetTempPath(), id),
        [new InstalledModelFile("model", $"ggml-{id}.bin", 10, new string('0', 64))],
        $"hash-{id}",
        DateTimeOffset.UnixEpoch));

    private sealed class Catalog : IModelCatalog
    {
        private readonly List<ModelCatalogEntry> entries =
            [.. new[] { "whisper-tiny", "whisper-base", "whisper-small", "whisper-medium", "whisper-large-v3" }.Select(Entry)];

        public IReadOnlyList<ModelCatalogEntry> Entries => entries;

        public ModelCatalogEntry? Find(string modelId) => entries.FirstOrDefault(entry => entry.ModelId == modelId);

        public ModelCatalogEntry? GetDefault(ModelPurpose purpose) => entries.FirstOrDefault(entry => entry.Purpose == purpose);
    }
}
