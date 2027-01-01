using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Ui.ViewModels.Dashboard;

/// <summary>
/// The newest entries of the activity log on the dashboard (MFC-868).
/// </summary>
public sealed class RecentActivityViewModel : ViewModelBase
{
    /// <summary>
    /// Gets the entries, newest first.
    /// </summary>
    public ObservableCollection<RecentActivityRow> Rows { get; } = [];

    /// <summary>
    /// Shows other entries. A row that reads the same stays, so a link with the focus keeps it.
    /// </summary>
    /// <param name="rows">The entries, newest first.</param>
    public void Show(IReadOnlyList<RecentActivityRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var at = Enumerable.Range(i, Math.Max(0, Rows.Count - i)).FirstOrDefault(j => Rows[j].Reads(row), -1);
            if (at < 0)
            {
                Rows.Insert(i, row);
            }
            else if (at != i)
            {
                Rows.Move(at, i);
            }
        }

        while (Rows.Count > rows.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }
    }
}

/// <summary>
/// One entry of the activity log on the dashboard.
/// </summary>
public sealed class RecentActivityRow
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RecentActivityRow"/> class.
    /// </summary>
    /// <param name="id">The event's ID.</param>
    /// <param name="when">The time of an entry of today, else the day.</param>
    /// <param name="title">The log's first line.</param>
    /// <param name="detail">The log's second line, which may be empty.</param>
    /// <param name="show">Runs "Show items", or <see langword="null"/> when the entry has no link.</param>
    public RecentActivityRow(Id<ActivityEvent> id, string when, string title, string detail, Action? show)
    {
        Id = id;
        When = when;
        Title = title;
        Detail = detail;
        ShowItemsCommand = show is null ? null : new RelayCommand(show);
    }

    /// <summary>Gets the event's ID.</summary>
    public Id<ActivityEvent> Id { get; }

    /// <summary>Gets the time of an entry of today, else the day.</summary>
    public string When { get; }

    /// <summary>Gets what happened.</summary>
    public string Title { get; }

    /// <summary>Gets the subject and the counts, which may be empty.</summary>
    public string Detail { get; }

    /// <summary>Gets the "Show items" link's command, or <see langword="null"/>.</summary>
    public IRelayCommand? ShowItemsCommand { get; }

    /// <summary>Gets what a screen reader says.</summary>
    public string AccessibleName => $"{When}, {Title}. {Detail}";

    internal bool Reads(RecentActivityRow other) =>
        Id == other.Id && When == other.When && Title == other.Title && Detail == other.Detail
        && (ShowItemsCommand is null) == (other.ShowItemsCommand is null);
}
