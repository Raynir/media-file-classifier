using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>
/// The pages of one list of the Report page: Previous, Next and going to a page (DNEW-31).
/// </summary>
/// <param name="localizer">UI strings.</param>
/// <param name="load">Loads the page the pager is on.</param>
public sealed partial class ReportPagerViewModel(Localizer localizer, Func<Task> load) : ViewModelBase
{
    /// <summary>Rows on a page.</summary>
    public const int PageSize = 50;

    /// <summary>Gets the page shown, from 1.</summary>
    [ObservableProperty]
    public partial int Page { get; private set; } = 1;

    /// <summary>Gets how many pages there are, at least 1.</summary>
    [ObservableProperty]
    public partial int PageCount { get; private set; } = 1;

    /// <summary>Gets or sets what the user typed in the page box.</summary>
    [ObservableProperty]
    public partial string PageInput { get; set; } = "1";

    /// <summary>Gets the rows before the page shown.</summary>
    public int Offset => (Page - 1) * PageSize;

    /// <summary>Gets whether there is more than one page.</summary>
    public bool HasPages => PageCount > 1;

    /// <summary>Gets "of 923".</summary>
    public string OfText => localizer.Format("Report_Page_Of", Format.Number(PageCount));

    /// <summary>
    /// Gets the rows before the page that would show of so many rows, without changing the pager.
    /// </summary>
    /// <param name="count">Rows of the whole list.</param>
    /// <returns>The offset.</returns>
    public int OffsetOf(int count) => (Math.Clamp(Page, 1, Pages(count)) - 1) * PageSize;

    /// <summary>
    /// Takes the number of rows, and keeps the page within it.
    /// </summary>
    /// <param name="count">Rows of the whole list.</param>
    public void SetCount(int count)
    {
        PageCount = Pages(count);
        Show(Page);
        OnPropertyChanged(nameof(HasPages));
        OnPropertyChanged(nameof(OfText));
    }

    /// <summary>Goes back to the first page, without loading it.</summary>
    public void Reset() => Show(1);

    private static int Pages(int count) => Math.Max(1, (count + PageSize - 1) / PageSize);

    private bool CanGoPrevious() => Page > 1;

    private bool CanGoNext() => Page < PageCount;

    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private Task PreviousAsync() => GoAsync(Page - 1);

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private Task NextAsync() => GoAsync(Page + 1);

    // Enter in the page box. Anything that is no number goes back to the page shown.
    [RelayCommand]
    private Task GoToAsync() =>
        GoAsync(int.TryParse(PageInput, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out var page) ? page : Page);

    private Task GoAsync(int page)
    {
        var before = Page;
        Show(page);
        return Page == before ? Task.CompletedTask : load();
    }

    private void Show(int page)
    {
        Page = Math.Clamp(page, 1, PageCount);
        PageInput = Page.ToString(CultureInfo.CurrentCulture);
        OnPropertyChanged(nameof(Offset));
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }
}
