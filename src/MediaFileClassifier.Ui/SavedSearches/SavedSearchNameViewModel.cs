using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.SavedSearches;

/// <summary>
/// The name field of the Save search popover and of the Rename saved search dialog (E09-S09-T02, D783, D785). The rule is
/// the collections' one: trimmed, 1 to 100 characters, unique ignoring case and surrounding spaces. It's checked as the
/// user types; Save stays disabled while the name is invalid. Enter saves and Esc cancels.
/// </summary>
public sealed partial class SavedSearchNameViewModel : ViewModelBase
{
    private readonly IReadOnlyList<string> others;
    private readonly Func<string, Task<string?>> save;
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="SavedSearchNameViewModel"/> class.
    /// </summary>
    /// <param name="title">The title, e.g. "Save search".</param>
    /// <param name="confirmLabel">The confirm button's text.</param>
    /// <param name="initialName">The name the field starts with, selected.</param>
    /// <param name="others">The names of the other saved searches.</param>
    /// <param name="save">Saves under a name; returns why it couldn't, or <see langword="null"/> when it did.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="summary">What is saved, e.g. <c>"beach" · Videos · Relevance</c>, or <see langword="null"/> to show none.</param>
    public SavedSearchNameViewModel(
        string title,
        string confirmLabel,
        string initialName,
        IReadOnlyList<string> others,
        Func<string, Task<string?>> save,
        Localizer localizer,
        string? summary = null)
    {
        ArgumentNullException.ThrowIfNull(others);
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(localizer);

        this.others = others;
        this.save = save;
        this.localizer = localizer;
        Title = title;
        ConfirmLabel = confirmLabel;
        Summary = summary;
        Name = initialName;
    }

    /// <summary>
    /// Raised once the user saved (<see langword="true"/>) or cancelled (<see langword="false"/>).
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Gets the title.
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// Gets the confirm button's text.
    /// </summary>
    public string ConfirmLabel { get; }

    /// <summary>
    /// Gets what is saved, or <see langword="null"/>.
    /// </summary>
    public string? Summary { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="Summary"/> shows.
    /// </summary>
    public bool HasSummary => Summary is not null;

    /// <summary>
    /// Gets the trimmed name that was saved, or <see langword="null"/>.
    /// </summary>
    public string? SavedName { get; private set; }

    /// <summary>
    /// Gets or sets the name typed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string Name { get; set; }

    /// <summary>
    /// Gets why the name can't be used, or an empty string.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether <see cref="Error"/> shows.
    /// </summary>
    public bool HasError => Error.Length > 0;

    /// <summary>
    /// Gets a value indicating whether the name can be saved now.
    /// </summary>
    public bool IsValid => Check(Name) is null && !IsSaving;

    /// <summary>
    /// Gets a value indicating whether the save runs.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial bool IsSaving { get; private set; }

    /// <summary>
    /// Makes a default name (D783): the text cut to 40 characters, or another description of the search, with " (2)",
    /// " (3)"… added while another saved search has it.
    /// </summary>
    /// <param name="basis">The description, before it's cut.</param>
    /// <param name="others">The names of the saved searches.</param>
    /// <returns>The name.</returns>
    public static string DefaultName(string basis, IReadOnlyCollection<string> others)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(others);
        const int MaxLength = 40;
        var name = basis.Trim();
        if (name.Length > MaxLength)
        {
            name = name[..MaxLength].TrimEnd();
        }

        if (!others.Any(other => SavedSearch.IsSameName(other, name)))
        {
            return name;
        }

        for (var number = 2; ; number++)
        {
            var numbered = $"{name} ({number})";
            if (!others.Any(other => SavedSearch.IsSameName(other, numbered)))
            {
                return numbered;
            }
        }
    }

    partial void OnNameChanged(string value) =>
        Error = Check(value) is { } error && value.Length > 0 ? error : string.Empty;

    private string? Check(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return localizer["SavedSearch_NameBlank"];
        }

        if (!SavedSearch.IsValidName(value))
        {
            return localizer["SavedSearch_NameTooLong"];
        }

        return others.Any(other => SavedSearch.IsSameName(other, value)) ? localizer.Format("SavedSearch_NameExists", value.Trim()) : null;
    }

    [RelayCommand(CanExecute = nameof(IsValid))]
    private async Task ConfirmAsync()
    {
        IsSaving = true;
        try
        {
            if (await save(Name) is { } error)
            {
                Error = error;
                return;
            }

            SavedName = Name.Trim();
            Answered?.Invoke(this, true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = localizer.Format("SavedSearch_SaveFailed", exception.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}
