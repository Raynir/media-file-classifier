using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFields;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.GetBulkMetadata;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Details;

/// <summary>
/// The "My fields" section of the single and the bulk editor (E07-S06-T03, D1185): every custom field of the library
/// with its input, empty ones too.
/// </summary>
public sealed partial class CustomFieldsSectionViewModel : ViewModelBase
{
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CustomFieldsSectionViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the use cases.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="logger">Logs a load that failed.</param>
    public CustomFieldsSectionViewModel(ISender sender, Localizer localizer, ILogger logger)
    {
        this.sender = sender;
        this.localizer = localizer;
        this.logger = logger;
        localizer.Changed += (_, _) =>
        {
            foreach (var input in Inputs)
            {
                input.RefreshLabels();
            }
        };
    }

    /// <summary>Raised when a staged change or an error of an input changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Gets the fields, in the dialog's order.</summary>
    public ObservableCollection<CustomFieldInputViewModel> Inputs { get; } = [];

    /// <summary>Gets a value indicating whether the library has custom fields.</summary>
    [ObservableProperty]
    public partial bool HasFields { get; private set; }

    /// <summary>Gets or sets a value indicating whether the section is open. The choice is remembered.</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    /// <summary>Gets a value indicating whether the Custom fields dialog can be opened from here.</summary>
    [ObservableProperty]
    public partial bool CanManage { get; private set; }

    /// <summary>Gets a value indicating whether a change is staged.</summary>
    public bool IsDirty => Inputs.Any(input => input.IsDirty);

    /// <summary>Gets a value indicating whether an input has a text that can't be saved.</summary>
    public bool HasError => Inputs.Any(input => input.Error is not null);

    /// <summary>Gets the settings that remember whether the section is open.</summary>
    private ISettingsService? Settings { get; set; }

    private Func<Task>? OpenDialog { get; set; }

    /// <summary>
    /// Connects the section to the app: where its open state is kept and how the dialog opens.
    /// </summary>
    /// <param name="settings">The settings.</param>
    /// <param name="manage">Opens the Custom fields dialog.</param>
    public void Connect(ISettingsService? settings, Func<Task>? manage)
    {
        Settings = settings;
        OpenDialog = manage;
        CanManage = manage is not null;
        if (settings is not null)
        {
            IsExpanded = !settings.Current.MyFieldsCollapsed;
        }
    }

    /// <summary>Gets the staged changes of a text that can be saved, as edits.</summary>
    /// <returns>The edits.</returns>
    internal IEnumerable<MetadataEdit> BuildEdits() => Inputs.Select(input => input.ToEdit()).OfType<MetadataEdit>();

    /// <summary>Gets the inputs with a staged change among these values.</summary>
    /// <param name="keys">The values.</param>
    /// <returns>The inputs.</returns>
    internal IEnumerable<CustomFieldInputViewModel> Staged(IReadOnlyList<MetadataKey> keys) =>
        Inputs.Where(input => input.IsDirty && keys.Contains(MetadataKey.OfCustomField(input.Id.Value)));

    /// <summary>Drops every staged change.</summary>
    internal void Discard()
    {
        foreach (var input in Inputs)
        {
            input.Discard();
        }
    }

    /// <summary>
    /// Reads the library's fields. A failure is logged, and gives <see langword="null"/>: the fields shown stay.
    /// </summary>
    /// <returns>The fields.</returns>
    internal async Task<IReadOnlyList<CustomFieldDefinition>?> GetDefinitionsAsync()
    {
        try
        {
            return (await sender.Send(new GetCustomFieldsQuery()))?.Fields ?? [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
            return null;
        }
    }

    /// <summary>
    /// Shows one item's values.
    /// </summary>
    /// <param name="definitions">The library's fields.</param>
    /// <param name="values">The item's values.</param>
    /// <param name="keepStaged">Whether staged changes stay.</param>
    /// <returns>The names of the fields whose stored value changed under a staged change.</returns>
    internal List<string> Load(
        IReadOnlyList<CustomFieldDefinition>? definitions,
        IReadOnlyDictionary<Id<CustomField>, CustomFieldValue>? values,
        bool keepStaged = false)
    {
        SetFields(definitions);
        var overlapping = new List<string>();
        foreach (var input in Inputs)
        {
            if (input.Load(values?.GetValueOrDefault(input.Id), keepStaged))
            {
                overlapping.Add(input.Name);
            }
        }

        OnChanged();
        return overlapping;
    }

    /// <summary>
    /// Shows what a selection has in every field.
    /// </summary>
    /// <param name="definitions">The library's fields.</param>
    /// <param name="view">The selection, or <see langword="null"/> for none.</param>
    /// <param name="keepStaged">Whether staged changes stay.</param>
    internal void LoadBulk(IReadOnlyList<CustomFieldDefinition>? definitions, BulkMetadataView? view, bool keepStaged = false)
    {
        SetFields(definitions);
        foreach (var input in Inputs)
        {
            input.LoadBulk(view?.CustomFields.GetValueOrDefault(input.Id), view?.ItemCount ?? 0, keepStaged);
        }

        OnChanged();
    }

    // An input stays while its field keeps its type, so a merge doesn't take the focus or a staged change away.
    private void SetFields(IReadOnlyList<CustomFieldDefinition>? definitions)
    {
        // The single, the bulk and Review's editor share the setting.
        if (Settings is { } settings)
        {
            IsExpanded = !settings.Current.MyFieldsCollapsed;
        }

        if (definitions is null)
        {
            return;
        }

        var existing = Inputs.ToDictionary(input => input.Id);
        var next = new List<CustomFieldInputViewModel>(definitions.Count);
        foreach (var definition in definitions.OrderBy(definition => definition.Field.Position))
        {
            if (existing.TryGetValue(definition.Field.Id, out var input) && input.Type == definition.Field.Type)
            {
                input.Redefine(definition);
            }
            else
            {
                input = new CustomFieldInputViewModel(definition, localizer);
                input.PropertyChanged += OnInputChanged;
            }

            next.Add(input);
        }

        if (!next.SequenceEqual(Inputs))
        {
            foreach (var gone in Inputs.Except(next))
            {
                gone.PropertyChanged -= OnInputChanged;
            }

            Inputs.Clear();
            foreach (var input in next)
            {
                Inputs.Add(input);
            }
        }

        HasFields = Inputs.Count > 0;
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (Settings is { } settings && settings.Current.MyFieldsCollapsed == value)
        {
            settings.Update(current => current with { MyFieldsCollapsed = !value });
        }
    }

    [RelayCommand]
    private Task ManageAsync() => OpenDialog?.Invoke() ?? Task.CompletedTask;

    private void OnInputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CustomFieldInputViewModel.IsDirty) or nameof(CustomFieldInputViewModel.Error))
        {
            OnChanged();
        }
    }

    private void OnChanged()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(HasError));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the custom fields failed.")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}
