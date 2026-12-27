using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Tests.Metadata;
using MediaFileClassifier.UseCases.CustomFields.CreateCustomField;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFields;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediatR;

namespace MediaFileClassifier.Infrastructure.Tests.CustomFields;

/// <summary>
/// A library with the use cases, and shortcuts for custom fields. Numbers and dates are in the invariant format.
/// </summary>
public abstract class CustomFieldTestBase : IAsyncLifetime
{
    private protected MetadataTestBed Bed { get; private set; } = null!;

    private protected ICustomFieldRepository Fields => Bed.Open.CustomFields;

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Bed = await MetadataTestBed.CreateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Bed.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected Task<T> SendAsync<T>(IRequest<T> request) => Bed.Sender.Send(request, Token);

    protected async Task<Id<CustomField>> CreateAsync(string name, CustomFieldType type, params string[] choices)
    {
        // The handlers read the culture of the caller; an async initializer doesn't pass it on.
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var result = await SendAsync(new CreateCustomFieldCommand(name, type, Choices: choices));
        Assert.Null(result.Error);
        return result.FieldId!.Value;
    }

    protected async Task<CustomFieldDefinition> FieldAsync(Id<CustomField> id) => (await Fields.GetAllAsync(cancellationToken: Token)).Single(field => field.Field.Id == id);

    protected async Task<string[]> NamesAsync() => [.. (await SendAsync(new GetCustomFieldsQuery())).Fields.Select(field => field.Field.Name)];

    protected async Task<CustomFieldValue> ChoiceAsync(Id<CustomField> field, string name)
    {
        var choice = (await FieldAsync(field)).Choices.Single(choice => choice.Name == name);
        return CustomFieldValue.FromChoice(choice.Id, choice.Name);
    }

    protected async Task SetAsync(MediaItem item, Id<CustomField> field, CustomFieldValue? value)
    {
        var result = await SendAsync(new EditMetadataCommand([item.Id], [new MetadataEdit.SetCustomField(field, value)]));
        Assert.Null(result.Error);
    }

    protected Task SetAsync(MediaItem item, Id<CustomField> field, string text) => SetAsync(item, field, CustomFieldValue.FromText(text));

    protected async Task<CustomFieldValue?> GetAsync(MediaItem item, Id<CustomField> field) => (await Bed.GetAsync(item)).GetCustomValue(field);

    protected async Task<HashSet<Id<MediaItem>>> SearchAsync(string text) =>
        [.. (await Bed.Open.Search.FindKeywordMatchesAsync(new KeywordSearch([text], SearchFilter.None, KeywordFieldWeights.Default, SortMode.Relevance, false, 0, 1000), Token)).Matches.Select(match => match.ItemId)];
}
