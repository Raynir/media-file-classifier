using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// A hand-built part of a settings category, for settings that a generated control can't show well, such as
/// model management under AI &amp; Models (E17-S01-T02). Register one as a singleton; its view model is shown
/// with the view that <see cref="ViewLocator"/> maps to it.
/// </summary>
/// <param name="Category">One of <c>SettingCategories</c>.</param>
/// <param name="LabelKey">Resource key of the section's heading, which search matches too.</param>
/// <param name="CreateViewModel">Creates the section's view model when the settings window first needs it.</param>
public sealed record CustomSettingsSection(string Category, string LabelKey, Func<ViewModelBase> CreateViewModel)
{
    /// <summary>
    /// Gets the position among the category's entries; lower comes first, and generated settings use their own order.
    /// </summary>
    public int Order { get; init; }

    /// <summary>
    /// Gets a value indicating whether the section's view model is an <see cref="IOptionalSection"/>. Only such a
    /// view model is created to ask whether the section is shown.
    /// </summary>
    public bool IsOptional { get; init; }

    /// <summary>
    /// Gets the settings the section draws itself. They get no generated row, and searching for one finds
    /// the section.
    /// </summary>
    public IReadOnlyList<SettingDefinition> Settings { get; init; } = [];
}

/// <summary>
/// A <see cref="CustomSettingsSection"/> in the settings window.
/// </summary>
public sealed class CustomSettingsSectionViewModel : SettingsEntryViewModel
{
    private readonly Lazy<ViewModelBase> content;
    private readonly bool isOptional;
    private readonly IReadOnlyList<SettingDefinition> settings;

    /// <summary>
    /// Initializes a new instance of the <see cref="CustomSettingsSectionViewModel"/> class.
    /// </summary>
    /// <param name="section">The section.</param>
    /// <param name="localizer">UI strings.</param>
    public CustomSettingsSectionViewModel(CustomSettingsSection section, Localizer localizer)
        : base(section.Category, section.LabelKey, localizer)
    {
        content = new Lazy<ViewModelBase>(() => Create(section));
        isOptional = section.IsOptional;
        settings = section.Settings;
    }

    /// <summary>
    /// Gets the section's own view model.
    /// </summary>
    public ViewModelBase Content => content.Value;

    /// <summary>
    /// Gets a value indicating whether the section and its heading are shown.
    /// </summary>
    public bool IsShown => !isOptional || Content is not IOptionalSection section || section.HasContent;

    /// <inheritdoc />
    public override bool Matches(string search) =>
        base.Matches(search) || settings.Any(setting => Localizer.Get(setting.LabelKey).Contains(search, StringComparison.CurrentCultureIgnoreCase));

    private ViewModelBase Create(CustomSettingsSection section)
    {
        var viewModel = section.CreateViewModel();
        if (viewModel is IOptionalSection optional)
        {
            optional.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(IOptionalSection.HasContent) or null or "")
                {
                    OnPropertyChanged(nameof(IsShown));
                }
            };
        }

        return viewModel;
    }
}
