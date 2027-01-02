using System.Globalization;
using System.Resources;
using Avalonia.Media.Imaging;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Guide;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Guide;

namespace MediaFileClassifier.Ui.Tests.Guide;

/// <summary>Topics made up for a test, with the real IDs.</summary>
internal sealed class FakeGuideTexts : IGuideTextSource
{
    public Dictionary<string, string> English { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Russian { get; } = new(StringComparer.Ordinal);

    public FakeGuideTexts Add(string id, string title, string body, string summary = "A summary.")
    {
        English[id + "_Title"] = title;
        English[id + "_Summary"] = summary;
        English[id + "_Body"] = body;
        return this;
    }

    public string? FindEnglish(string key) => English.GetValueOrDefault(key);

    public string? FindTranslation(string key, CultureInfo culture)
        => culture.TwoLetterISOLanguageName == "ru" ? Russian.GetValueOrDefault(key) : null;

    /// <summary>Three topics that link to each other.</summary>
    public static FakeGuideTexts Sample() => new FakeGuideTexts()
        .Add(
            "add-files",
            "Add folders and files",
            """
            ## Add a folder {#add-folder}
            1. Choose {command:library.add-folder} in the **Library** menu.
            2. Read {topic:search#words|about searching} and open {settings:library|the settings}.
            3. Keep a copy with {command:library.back-up}.
            {picture:main|Above your media.|Two buttons}
            ## Drag and drop {#drag-and-drop}
            Drop files on the window. Open the palette with {command:view.command-palette}.
            ## Remove a folder {#remove-folder}
            Your files are never touched.
            """,
            "Tell the app where your photos are.")
        .Add("search", "Search by description", "## Words {#words}\nType what you see, such as a red tram.")
        .Add("libraries", "Libraries", "## Backups {#backups}\nA library can be backed up. Поиск работает и по-русски.");
}

internal sealed class FakeGuideHost : IGuideHost
{
    private Action? dialogsChanged;

    public bool IsDialogOpen { get; private set; }

    public List<string> Ran { get; } = [];

    public List<string> OpenedSettings { get; } = [];

    public void SetDialogOpen(bool open)
    {
        IsDialogOpen = open;
        dialogsChanged?.Invoke();
    }

    public IDisposable WatchDialogs(Action changed)
    {
        dialogsChanged += changed;
        return new Stop(() => dialogsChanged -= changed);
    }

    public void Run(AppCommand command) => Ran.Add(command.Id);

    public void OpenSettings(string category) => OpenedSettings.Add(category);

    private sealed class Stop(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }
}

internal sealed class FakeGuidePictures : IGuidePictures
{
    public Func<string, bool, Bitmap?> Find { get; set; } = (_, _) => null;

    public List<(string Name, bool Dark)> Asked { get; } = [];

    public Bitmap? Load(string topicId, string name, bool dark, string language)
    {
        Asked.Add(($"{topicId}/{name}", dark));
        return Find(name, dark);
    }
}

/// <summary>A guide view model over the app's real commands.</summary>
internal sealed record GuideRig(GuideViewModel Model, FakeGuideHost Host, FakeGuidePictures Pictures, CommandRegistry Commands, Localizer Localizer)
{
    public static Localizer NewLocalizer(string culture = "en") => new(
        new ResourceManager("MediaFileClassifier.Ui.Resources.Strings", typeof(Localizer).Assembly))
    {
        Culture = CultureInfo.GetCultureInfo(culture),
    };

    public static GuideRig Create(CommandRegistry commands, IGuideTextSource? source = null, Localizer? localizer = null)
    {
        localizer ??= NewLocalizer();
        var host = new FakeGuideHost();
        var pictures = new FakeGuidePictures();
        var model = new GuideViewModel(new GuideTexts(source ?? FakeGuideTexts.Sample(), localizer), commands, host, pictures, localizer);
        return new GuideRig(model, host, pictures, commands, localizer);
    }
}
