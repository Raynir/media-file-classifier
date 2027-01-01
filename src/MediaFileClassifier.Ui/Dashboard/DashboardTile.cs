using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// A tile under "Your library" (D1358): a title, a figure and up to a few lines, and a click. It always shows.
/// </summary>
public sealed partial class DashboardTile : DashboardElement<TileFigures>
{
    private readonly Action open;

    /// <summary>
    /// Initializes a new instance of the <see cref="DashboardTile"/> class.
    /// </summary>
    /// <param name="id">Unique ID, e.g. <c>library.items</c>.</param>
    /// <param name="titleKey">The resource key of the title.</param>
    /// <param name="order">The position among the tiles.</param>
    /// <param name="load">Reads the figures. An exception shows "Couldn't load." on this tile alone.</param>
    /// <param name="open">What a click opens.</param>
    /// <param name="opensKey">The resource key of the sentence that tells a screen reader what opens.</param>
    public DashboardTile(string id, string titleKey, int order, Func<CancellationToken, Task<TileFigures?>> load, Action open, string opensKey)
        : base(id, titleKey, order, load)
    {
        ArgumentNullException.ThrowIfNull(open);
        this.open = open;
        OpensKey = opensKey;
    }

    /// <summary>
    /// Gets the resource key of the sentence that tells what opens.
    /// </summary>
    public string OpensKey { get; }

    /// <summary>
    /// Gets that sentence, localized.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial string Opens { get; internal set; } = string.Empty;

    /// <summary>
    /// Gets the lines under the figure. They are updated in place, so a line keeps the keyboard focus.
    /// </summary>
    public ObservableCollection<DashboardLine> Lines { get; } = [];

    /// <summary>
    /// Gets the figure, "–" while it takes long, or nothing.
    /// </summary>
    public string Value => Figures?.Value ?? (ShowsPlaceholder ? "–" : string.Empty);

    /// <summary>
    /// Gets how full the progress bar is, from 0 to 1.
    /// </summary>
    public double Progress => Figures?.Progress ?? 0;

    /// <summary>
    /// Gets a value indicating whether the tile has a progress bar.
    /// </summary>
    public bool HasProgress => Figures?.Progress is not null;

    /// <summary>
    /// Gets the text next to the progress bar, e.g. "89%".
    /// </summary>
    public string? ProgressText => Figures?.ProgressText;

    /// <summary>
    /// Gets the parts of the stacked bar, or nothing when fewer than two are above zero.
    /// </summary>
    public IReadOnlyList<DashboardLine> Bar { get; private set; } = [];

    /// <summary>
    /// Gets a value indicating whether the tile has a stacked bar.
    /// </summary>
    public bool HasBar => Bar.Count > 0;

    /// <summary>
    /// Gets the tile's button, e.g. Resume, or <see langword="null"/>.
    /// </summary>
    public DashboardButton? Button => Figures?.Button;

    /// <summary>
    /// Gets everything the tile says, for a screen reader.
    /// </summary>
    public string AccessibleName
    {
        get
        {
            var title = Figures is null ? $"{Title}." : $"{Title}: {string.Join(' ', new[] { Value, ProgressText }.Where(text => !string.IsNullOrEmpty(text)))}.";
            var lines = Lines.Count == 0 ? string.Empty : $" {string.Join(", ", Lines.Select(line => line.Text))}.";
            return $"{title}{lines} {Opens}";
        }
    }

    /// <summary>
    /// Opens what the tile counts.
    /// </summary>
    [RelayCommand]
    public void Open() => open();

    /// <inheritdoc />
    protected override void Apply(TileFigures? figures)
    {
        var lines = figures?.Lines ?? [];
        for (var i = 0; i < lines.Count; i++)
        {
            if (i < Lines.Count)
            {
                Lines[i].Show(lines[i]);
            }
            else
            {
                Lines.Add(new DashboardLine(lines[i]));
            }
        }

        while (Lines.Count > lines.Count)
        {
            Lines.RemoveAt(Lines.Count - 1);
        }

        var parts = Lines.Where(line => line is { Color: not null, Share: > 0 }).ToList();
        Bar = parts.Count > 1 ? parts : [];
        OnPropertyChanged(string.Empty);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(ShowsPlaceholder))
        {
            OnPropertyChanged(nameof(Value));
        }
        else if (e.PropertyName == nameof(Title))
        {
            OnPropertyChanged(nameof(AccessibleName));
        }
    }
}

/// <summary>
/// What a tile shows.
/// </summary>
/// <param name="Value">The figure, already formatted.</param>
public sealed record TileFigures(string Value)
{
    /// <summary>
    /// Gets the lines under the figure. Those with a color are also the parts of a stacked bar.
    /// </summary>
    public IReadOnlyList<TileLine> Lines { get; init; } = [];

    /// <summary>
    /// Gets how full the progress bar is, from 0 to 1, or <see langword="null"/> for no progress bar.
    /// </summary>
    public double? Progress { get; init; }

    /// <summary>
    /// Gets the text next to the progress bar, which mustn't rely on the bar alone.
    /// </summary>
    public string? ProgressText { get; init; }

    /// <summary>
    /// Gets a button under the lines, or <see langword="null"/>.
    /// </summary>
    public DashboardButton? Button { get; init; }
}

/// <summary>
/// A line of a tile.
/// </summary>
/// <param name="Text">The text, localized.</param>
/// <param name="Open">What a click on the line opens, or <see langword="null"/> for text only.</param>
/// <param name="Color">The color of its square and its part of the stacked bar, or <see langword="null"/>.</param>
/// <param name="Share">How large its part of the stacked bar is, in any unit.</param>
public sealed record TileLine(string Text, Action? Open = null, ChartColor? Color = null, double Share = 0);

/// <summary>
/// The colors of the dashboard's charts (D1362).
/// </summary>
public enum ChartColor
{
    /// <summary>
    /// Images, and the chart by year.
    /// </summary>
    Images,

    /// <summary>
    /// Animated images.
    /// </summary>
    Animated,

    /// <summary>
    /// Videos.
    /// </summary>
    Videos,
}

/// <summary>
/// A button on a tile or in an attention row.
/// </summary>
/// <param name="Label">The label, localized.</param>
/// <param name="Command">What it runs, usually an <see cref="Commands.AppCommand"/>; disabled, the button is too.</param>
/// <param name="ToolTip">Says more, such as why it is disabled, or <see langword="null"/>.</param>
public sealed record DashboardButton(string Label, ICommand Command, string? ToolTip = null);

/// <summary>
/// A line of a tile as the view shows it.
/// </summary>
public sealed partial class DashboardLine : ObservableObject
{
    private TileLine line;

    /// <summary>
    /// Initializes a new instance of the <see cref="DashboardLine"/> class.
    /// </summary>
    /// <param name="line">What it shows.</param>
    public DashboardLine(TileLine line)
    {
        this.line = line;
    }

    /// <summary>
    /// Gets the text.
    /// </summary>
    public string Text => line.Text;

    /// <summary>
    /// Gets a value indicating whether a click opens something.
    /// </summary>
    public bool IsLink => line.Open is not null;

    /// <summary>
    /// Gets the color, or <see langword="null"/>.
    /// </summary>
    public ChartColor? Color => line.Color;

    /// <summary>
    /// Gets the size of its part of the stacked bar.
    /// </summary>
    public double Share => line.Share;

    /// <summary>
    /// Shows another line in its place.
    /// </summary>
    /// <param name="next">The line.</param>
    internal void Show(TileLine next)
    {
        line = next;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Opens what the line counts.
    /// </summary>
    [RelayCommand]
    private void Open() => line.Open?.Invoke();
}
