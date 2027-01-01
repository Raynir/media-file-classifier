using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// A row under "Needs attention" (D1358). It shows only while it has figures, or when they couldn't be read.
/// </summary>
public sealed partial class AttentionRow : DashboardElement<AttentionFigures>
{
    private readonly Action open;

    /// <summary>
    /// Initializes a new instance of the <see cref="AttentionRow"/> class.
    /// </summary>
    /// <param name="id">Unique ID, e.g. <c>items.missing</c>.</param>
    /// <param name="titleKey">The resource key of a short name without a number, shown when the figures can't be read.</param>
    /// <param name="order">The position among the rows: problems first, then things to do.</param>
    /// <param name="severity">The row's icon.</param>
    /// <param name="load">Reads the figures, or gives <see langword="null"/> when nothing needs attention.</param>
    /// <param name="open">What a click opens.</param>
    /// <param name="opensKey">The resource key of the sentence that tells a screen reader what opens.</param>
    public AttentionRow(
        string id,
        string titleKey,
        int order,
        AttentionSeverity severity,
        Func<CancellationToken, Task<AttentionFigures?>> load,
        Action open,
        string opensKey)
        : base(id, titleKey, order, load)
    {
        ArgumentNullException.ThrowIfNull(open);
        this.open = open;
        Severity = severity;
        OpensKey = opensKey;
    }

    /// <summary>
    /// Gets the severity.
    /// </summary>
    public AttentionSeverity Severity { get; }

    /// <summary>
    /// Gets the resource key of the sentence that tells what opens.
    /// </summary>
    public string OpensKey { get; }

    /// <summary>
    /// Gets a value indicating whether the row may show while a library's first import runs, when most figures say
    /// little yet.
    /// </summary>
    public bool ShowsDuringFirstImport { get; init; }

    /// <summary>
    /// Gets the severity in words, localized.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial string SeverityName { get; internal set; } = string.Empty;

    /// <summary>
    /// Gets what opens, localized.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial string Opens { get; internal set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether there is something to show.
    /// </summary>
    public bool HasSomething => HasFailed || Figures is not null;

    /// <summary>
    /// Gets what needs attention, or the title when it isn't known.
    /// </summary>
    public string Text => Figures?.Text ?? Title;

    /// <summary>
    /// Gets more about it, or <see langword="null"/>.
    /// </summary>
    public string? Detail => Figures?.Detail;

    /// <summary>
    /// Gets the row's button, e.g. Retry, or <see langword="null"/>.
    /// </summary>
    public DashboardButton? Button => Figures?.Button;

    /// <summary>
    /// Gets everything the row says, for a screen reader.
    /// </summary>
    public string AccessibleName => string.IsNullOrEmpty(Detail) ? $"{SeverityName}. {Text}. {Opens}" : $"{SeverityName}. {Text}. {Detail}. {Opens}";

    /// <summary>
    /// Opens what needs attention.
    /// </summary>
    [RelayCommand]
    public void Open() => open();

    /// <inheritdoc />
    protected override void Apply(AttentionFigures? figures) => OnPropertyChanged(string.Empty);
}

/// <summary>
/// What an attention row shows.
/// </summary>
/// <param name="Text">The text with its number, localized, e.g. "34 missing files".</param>
/// <param name="Detail">More about it, or <see langword="null"/>.</param>
/// <param name="Button">A button at the end of the row, or <see langword="null"/>.</param>
public sealed record AttentionFigures(string Text, string? Detail = null, DashboardButton? Button = null);

/// <summary>
/// How serious an attention row is. It picks the icon.
/// </summary>
public enum AttentionSeverity
{
    /// <summary>
    /// Something is broken.
    /// </summary>
    Error,

    /// <summary>
    /// Something went wrong for some items or folders.
    /// </summary>
    Warning,

    /// <summary>
    /// Something to do.
    /// </summary>
    Information,
}
