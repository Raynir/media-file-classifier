using System.Text.Json;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Infrastructure.Settings;
using MediaFileClassifier.Testing.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Settings;

/// <summary>
/// Tests for <see cref="JsonSettingsService"/>.
/// </summary>
public sealed class JsonSettingsServiceTests : IDisposable
{
    private readonly TemporaryFolder temp = new();
    private readonly string dataDirectory;
    private readonly AppPaths appPaths;

    public JsonSettingsServiceTests()
    {
        dataDirectory = temp.Combine("data");
        appPaths = new AppPaths(dataDirectory);
    }

    [Fact]
    public void Current_MissingFile_ReturnsDefaults()
    {
        var service = CreateService();

        Assert.Equal(new AppSettings(), service.Current);
    }

    [Fact]
    public void Current_CorruptFile_ReturnsDefaultsAndKeepsCorruptCopy()
    {
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(appPaths.SettingsFile, "{ not json");

        var service = CreateService();

        Assert.Equal(new AppSettings(), service.Current);
        Assert.Equal("{ not json", File.ReadAllText(appPaths.SettingsFile + ".corrupt"));
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1.5 }""")]
    [InlineData("""{ "schemaVersion": 1, "providers": "x" }""")]
    public void Current_MalformedOldFile_ReturnsDefaults(string json)
    {
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(appPaths.SettingsFile, json);

        var service = CreateService();

        Assert.Equal(new AppSettings(), service.Current with { SchemaVersion = AppSettings.CurrentSchemaVersion });
    }

    [Fact]
    public void Save_ThenLoadInNewService_RoundTripsValues()
    {
        var settings = new AppSettings
        {
            LastLibraryPath = @"D:\Media\Library",
            MainWindow = new WindowPlacement(100, 200, 1024, 768, IsMaximized: true),
            Values = SettingValues.Empty
                .With("ai.openAiCompatibleEndpoint", JsonSerializer.SerializeToElement("http://localhost:1234/v1"))
                .With("library.retainedPreviousRuns", JsonSerializer.SerializeToElement(3)),
        };

        CreateService().Save(settings);
        CreateService().Save(settings);
        var loaded = CreateService().Current;

        Assert.Equal(settings, loaded);
        Assert.False(File.Exists(appPaths.SettingsFile + ".tmp"));
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsTheMainWindowLayout()
    {
        var layout = new MainWindowLayout(new PanelLayout(true, true, 300), new PanelLayout(false, false, 420));
        MonitorPlacement[] placements =
        [
            new("0,0,2560x1440@1.5", new WindowPlacement(10, 20, 1200, 700, IsMaximized: true)),
            new("0,0,1920x1080@1", new WindowPlacement(0, 0, 1280, 800, IsMaximized: false)),
        ];

        CreateService().Save(new AppSettings { MainWindowLayout = layout, MainWindowPlacements = placements });
        var loaded = CreateService().Current;

        Assert.Equal(layout, loaded.MainWindowLayout);
        Assert.Equal(placements, loaded.MainWindowPlacements);
    }

    [Fact]
    public void Current_Version1File_MovesTheEndpointIntoValues()
    {
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(appPaths.SettingsFile, """
            {
              "schemaVersion": 1,
              "lastLibraryPath": "D:\\Media",
              "providers": { "openAiCompatibleEndpoint": "http://localhost:11434" }
            }
            """);

        var settings = CreateService().Current;

        Assert.Equal(@"D:\Media", settings.LastLibraryPath);
        Assert.Equal("http://localhost:11434", settings.Values[KnownSettings.OpenAiCompatibleEndpoint.Key].GetString());
    }

    [Fact]
    public void Current_TypedProcessingSection_MovesIntoTheRegisteredValues()
    {
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(appPaths.SettingsFile, """
            {
              "schemaVersion": 2,
              "processing": { "cpuConcurrency": 3, "confirmQuitWhileProcessing": false, "resumeOnOpen": "ask" },
              "values": { "processing.cpuConcurrency": 5 }
            }
            """);
        var service = CreateService();

        var settings = service.Current;
        service.Save(settings);

        Assert.Equal("quit", settings.Values["general.closeWindow"].GetString());
        Assert.Equal("ask", settings.Values["processing.resumeOnOpen"].GetString());
        Assert.Equal(5, settings.Values["processing.cpuConcurrency"].GetInt32());
        Assert.DoesNotContain("\"processing\":", File.ReadAllText(appPaths.SettingsFile), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "processing.confirmQuitWhileProcessing": false }""", CloseWindowBehavior.Quit)]
    [InlineData("""{ "processing.confirmQuitWhileProcessing": true }""", CloseWindowBehavior.Ask)]
    [InlineData("""{ "processing.confirmQuitWhileProcessing": "off" }""", CloseWindowBehavior.Ask)]
    [InlineData("""{ }""", CloseWindowBehavior.Ask)]
    [InlineData("""{ "processing.confirmQuitWhileProcessing": false, "general.closeWindow": "alwaysKeepRunning" }""", CloseWindowBehavior.AlwaysKeepRunning)]
    public void Current_AskBeforeQuitting_BecomesWhatClosingTheWindowDoes(string values, CloseWindowBehavior expected)
    {
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(appPaths.SettingsFile, $$"""{ "schemaVersion": 2, "values": {{values}} }""");
        var service = CreateService();

        service.Save(service.Current);
        var settings = CreateService().Current;

        var stored = settings.Values.TryGetValue(KnownSettings.CloseWindow.Key, out var value) ? value.GetString() : "ask";
        Assert.Equal(expected, Enum.Parse<CloseWindowBehavior>(stored!, ignoreCase: true));
        Assert.DoesNotContain("confirmQuitWhileProcessing", File.ReadAllText(appPaths.SettingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void Current_FileOfVersion1110_KeepsValuesOfSettingsThatMovedToAnotherCategory()
    {
        // 1.12.0 moved two settings from General to Search (MFC-1260): values are stored by key alone.
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(
            appPaths.SettingsFile,
            """{ "schemaVersion": 2, "values": { "search.showFiltersAsOperators": true, "search.savedSearchCounts": false } }""");

        var values = CreateService().Current.Values;

        Assert.True(values["search.showFiltersAsOperators"].GetBoolean());
        Assert.False(values["search.savedSearchCounts"].GetBoolean());
    }

    [Fact]
    public void Save_WritesTheCurrentSchemaVersionWithoutProviders()
    {
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(appPaths.SettingsFile, """{ "schemaVersion": 1, "providers": { "openAiCompatibleEndpoint": "" } }""");
        var service = CreateService();

        service.Save(service.Current);

        var json = File.ReadAllText(appPaths.SettingsFile);
        Assert.Contains("\"schemaVersion\": 2", json, StringComparison.Ordinal);
        Assert.DoesNotContain("providers", json, StringComparison.Ordinal);
        Assert.Empty(CreateService().Current.Values);
    }

    [Fact]
    public void Update_ChangesAndStoresTheCurrentSettings()
    {
        var service = CreateService();
        service.Save(new AppSettings { LastLibraryPath = "a" });

        var updated = service.Update(settings => settings with { Values = settings.Values.With("x", JsonSerializer.SerializeToElement(true)) });

        Assert.Equal("a", updated.LastLibraryPath);
        Assert.Same(updated, service.Current);
        Assert.True(CreateService().Current.Values["x"].GetBoolean());
    }

    [Fact]
    public void Current_LayoutSavedBeforeTheStatusBar_ShowsTheStatusBar()
    {
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(
            appPaths.SettingsFile,
            """
            {
              "mainWindowLayout": {
                "navigation": { "isVisible": true, "isCollapsed": false, "width": 240 },
                "details": { "isVisible": true, "isCollapsed": false, "width": 320 }
              }
            }
            """);

        Assert.True(CreateService().Current.MainWindowLayout!.IsStatusBarVisible);
    }

    public void Dispose()
    {
        temp.Dispose();
    }

    private JsonSettingsService CreateService() => new(appPaths, NullLogger<JsonSettingsService>.Instance);
}
