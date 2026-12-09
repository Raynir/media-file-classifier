using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.SavedSearches;

/// <summary>
/// The star button in the search box (E09-S09-T02, D783, D784). With nothing opened it opens the Save search popover;
/// after a saved search was opened or saved, the star is filled while the current search equals it and shows a dot once
/// it differs, and clicking it opens a menu: Update (only when it differs), Save as new search…, Rename…, Delete….
/// </summary>
public sealed partial class SaveSearchButtonViewModel : ViewModelBase
{
    private readonly SearchResultSource source;
    private readonly SavedSearchManager manager;
    private readonly Localizer localizer;
    private readonly Func<FilterBarViewModel>? filters;
    private readonly SortBarViewModel? sort;

    /// <summary>
    /// Initializes a new instance of the <see cref="SaveSearchButtonViewModel"/> class.
    /// </summary>
    /// <param name="source">The current search.</param>
    /// <param name="manager">Saves and changes saved searches.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="filters">Describes the active filters for the summary and the default name, or <see langword="null"/>.</param>
    /// <param name="sort">Names the order for the summary, or <see langword="null"/>.</param>
    public SaveSearchButtonViewModel(
        SearchResultSource source,
        SavedSearchManager manager,
        Localizer localizer,
        Func<FilterBarViewModel>? filters = null,
        SortBarViewModel? sort = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(manager);
        this.source = source;
        this.manager = manager;
        this.localizer = localizer;
        this.filters = filters;
        this.sort = sort;
        source.Changed += (_, _) => Post(Refresh);
        manager.Changed += (_, _) => Post(Refresh);
        Refresh();
    }

    /// <summary>
    /// Raised when the popover or the menu should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets a value indicating whether there is something to save: text, a picture, "find similar" or a filter.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnabled))]
    public partial bool CanSave { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the current search was opened from, or saved as, a saved search.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnabled), nameof(IsFilled), nameof(IsOutline))]
    public partial bool IsOpened { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the current search differs from the opened saved search.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    public partial bool IsModified { get; private set; }

    /// <summary>
    /// Gets the button's tooltip, which the screen reader's help text repeats.
    /// </summary>
    [ObservableProperty]
    public partial string ToolTipText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the button's accessible name; the modified state is in it, never in colour alone.
    /// </summary>
    [ObservableProperty]
    public partial string AutomationName { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the menu's Update item text, e.g. <c>Update "Beach videos"</c>.
    /// </summary>
    [ObservableProperty]
    public partial string UpdateLabel { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the Save search form while the popover shows it, or <see langword="null"/> while it shows the menu.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasForm), nameof(IsMenuShown))]
    public partial SavedSearchNameViewModel? Form { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the popover shows the form.
    /// </summary>
    public bool HasForm => Form is not null;

    /// <summary>
    /// Gets a value indicating whether the popover shows the menu.
    /// </summary>
    public bool IsMenuShown => Form is null;

    /// <summary>
    /// Gets a value indicating whether the button can be clicked.
    /// </summary>
    public bool IsEnabled => CanSave || IsOpened;

    /// <summary>
    /// Gets a value indicating whether the star is filled.
    /// </summary>
    public bool IsFilled => IsOpened;

    /// <summary>
    /// Gets a value indicating whether the star is an outline.
    /// </summary>
    public bool IsOutline => !IsOpened;

    /// <summary>
    /// Sets up what the popover shows as it opens: the Save search form, or the menu of the opened saved search.
    /// </summary>
    /// <returns>A task that completes when the form is ready.</returns>
    public async Task PrepareAsync()
    {
        Refresh();
        Form = null;
        if (!IsOpened)
        {
            await BeginSaveAsync();
        }
    }

    /// <summary>
    /// Shows the Save search form with a default name and a summary of what is saved.
    /// </summary>
    /// <returns>A task that completes when the form shows.</returns>
    [RelayCommand]
    public async Task SaveAsNewAsync() => await BeginSaveAsync();

    /// <summary>
    /// Overwrites the opened saved search with the current search.
    /// </summary>
    /// <returns>A task that completes when it's updated.</returns>
    [RelayCommand(CanExecute = nameof(IsModified))]
    public async Task UpdateAsync()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        await manager.UpdateAsync(source.Capture());
    }

    /// <summary>
    /// Renames the opened saved search.
    /// </summary>
    /// <returns>A task that completes when the dialog closed.</returns>
    [RelayCommand]
    public async Task RenameAsync()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        if (manager.Opened is { } opened)
        {
            await manager.RenameAsync(opened.Id, opened.Name);
        }
    }

    /// <summary>
    /// Deletes the opened saved search once the user confirms.
    /// </summary>
    /// <returns>A task that completes when the dialog closed.</returns>
    [RelayCommand]
    public async Task DeleteAsync()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        if (manager.Opened is { } opened)
        {
            await manager.DeleteAsync(opened.Id, opened.Name);
        }
    }

    private static void Post(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    private async Task BeginSaveAsync()
    {
        var search = source.Capture();
        if (!search.HasContent)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        var names = await manager.NamesAsync();
        var chips = filters?.Invoke().Chips.Select(chip => chip.Text).ToList() ?? [];
        var form = new SavedSearchNameViewModel(
            localizer["SavedSearch_SaveTitle"],
            localizer["SavedSearch_SaveConfirm"],
            SavedSearchNameViewModel.DefaultName(Basis(search, chips), names),
            names,
            name => manager.SaveAsync(name, search),
            localizer,
            Summarize(search, chips));
        form.Answered += (_, _) =>
        {
            if (ReferenceEquals(Form, form))
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
        };
        Form = form;
    }

    // The default name (D783): the text; with no text, the filters; "Like {file}" or "Similar to {item}".
    private string Basis(SearchDefinition search, IReadOnlyList<string> chips) => search switch
    {
        { Image: { } image } => localizer.Format("SavedSearch_DefaultImage", image.Name),
        { Similar: { } similar } => localizer.Format("SavedSearch_DefaultSimilar", similar.Name),
        _ when search.Text.Trim().Length > 0 => search.Text,
        _ => chips.Count > 0 ? string.Join(" · ", chips) : localizer["SavedSearch_DefaultFilters"],
    };

    // What is saved: the text, picture or items, the filters, and the order.
    private string Summarize(SearchDefinition search, IReadOnlyList<string> chips)
    {
        List<string> parts = [];
        if (search.Image is { } image)
        {
            parts.Add(localizer.Format("SavedSearch_DefaultImage", image.Name));
        }
        else if (search.Similar is { } similar)
        {
            parts.Add(similar.IsSingle ? localizer.Format("Search_SimilarTo", similar.Name) : localizer.Format("Search_SimilarToMany", similar.ItemIds.Count));
        }
        else if (search.Text.Trim().Length > 0)
        {
            parts.Add($"“{search.Text.Trim()}”");
        }

        parts.AddRange(chips);
        if (sort?.SelectedMode is { } mode)
        {
            parts.Add(mode.Text);
        }

        return string.Join(" · ", parts);
    }

    private void Refresh()
    {
        var current = source.Capture();
        CanSave = current.HasContent;
        var opened = manager.Opened;
        IsOpened = opened is not null;
        IsModified = opened is not null && !opened.Search.IsSameSearch(current);
        UpdateLabel = opened is null ? string.Empty : localizer.Format("SavedSearch_Update", opened.Name);
        (ToolTipText, AutomationName) = opened switch
        {
            null when !CanSave => (localizer["SavedSearch_NothingToSave"], localizer["SavedSearch_SaveName"]),
            null => (localizer["SavedSearch_Save"], localizer["SavedSearch_SaveName"]),
            _ when IsModified => (localizer.Format("SavedSearch_UpdateTip", opened.Name), localizer.Format("SavedSearch_UpdateName", opened.Name)),
            _ => (localizer.Format("SavedSearch_SavedAs", opened.Name), localizer.Format("SavedSearch_SavedAs", opened.Name)),
        };
    }
}
