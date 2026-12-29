using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.CustomFields;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.ViewModels.CustomFields;
using MediaFileClassifier.UseCases.CustomFields;
using MediaFileClassifier.UseCases.CustomFields.CheckCustomFieldType;
using MediaFileClassifier.UseCases.CustomFields.CreateCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomFieldChoice;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFields;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFieldSearches;
using MediaFileClassifier.UseCases.CustomFields.ReorderCustomFields;
using MediaFileClassifier.UseCases.CustomFields.UndoCustomFieldOperation;
using MediaFileClassifier.UseCases.CustomFields.UpdateCustomField;
using MediaFileClassifier.UseCases.Metadata.History.Pruning;

namespace MediaFileClassifier.Ui.Tests.CustomFields;

/// <summary>
/// The dialog's view model over fields held in memory.
/// </summary>
internal sealed class CustomFieldsBed
{
    public CustomFieldsBed() => Model = new CustomFieldsViewModel(Sender, TestLocalizer.EnUs(), Dialogs);

    public FieldSender Sender { get; } = new();

    public FakeDialogs Dialogs { get; } = new();

    public CustomFieldsViewModel Model { get; }

    public CustomFieldDefinition Add(string name, CustomFieldType type, int used = 0, params string[] choices)
    {
        var field = new CustomField { Id = Id<CustomField>.New(), Name = name, Type = type, Position = Sender.Fields.Count, CreatedAt = DateTimeOffset.UnixEpoch };
        var definition = new CustomFieldDefinition(field, [.. choices.Select((choice, index) => new CustomFieldChoice { Id = Id<CustomFieldChoice>.New(), FieldId = field.Id, Name = choice, Position = index })]);
        Sender.Fields.Add(definition);
        Sender.FieldUsage[field.Id] = used;
        foreach (var choice in definition.Choices)
        {
            Sender.ChoiceUsage[choice.Id] = used;
        }

        return definition;
    }

    internal sealed class FieldSender : FakeSender
    {
        public List<CustomFieldDefinition> Fields { get; } = [];

        public Dictionary<Id<CustomField>, int> FieldUsage { get; } = [];

        public Dictionary<Id<CustomFieldChoice>, int> ChoiceUsage { get; } = [];

        public List<DeletedCustomField> Deleted { get; } = [];

        // The names of the saved searches that filter by a field.
        public List<string> Searches { get; } = [];

        public List<object> Changes { get; } = [];

        public CustomFieldTypeCheck Check { get; set; } = new(0, [], 0);

        // What the next change answers instead of succeeding.
        public CustomFieldResult? Refusal { get; set; }

        protected override object? Handle(object request) => request switch
        {
            GetCustomFieldsQuery => new CustomFieldsView([.. Fields], new CustomFieldUsage(FieldUsage, ChoiceUsage), [.. Deleted]),
            GetCustomFieldSearchesQuery => (IReadOnlyList<string>)[.. Searches],
            GetHistorySettingsQuery => new HistorySettings(HistoryRetention.OneYear, DateTimeOffset.UnixEpoch),
            CheckCustomFieldTypeQuery => Check,
            CreateCustomFieldCommand create => Change(create, () => Create(create)),
            UpdateCustomFieldCommand update => Change(update, () => Done(update.Field.FieldId, Fields.First(field => field.Field.Id == update.Field.FieldId).Field.Type != update.Field.Type)),
            DeleteCustomFieldCommand delete => Change(delete, () => Delete(delete.FieldId)),
            DeleteCustomFieldChoiceCommand choice => Change(choice, () => Done(Fields[0].Field.Id, undoable: true)),
            ReorderCustomFieldsCommand order => Change(order, () => Reorder(order.FieldIds)),
            UndoCustomFieldOperationCommand undo => Change(undo, () => Done(Fields.FirstOrDefault()?.Field.Id, undoable: false)),
            _ => base.Handle(request),
        };

        private static CustomFieldResult Done(Id<CustomField>? field, bool undoable) =>
            new() { FieldId = field, OperationId = undoable ? Id<MetadataOperation>.New() : null };

        private CustomFieldResult Change(object request, Func<CustomFieldResult> apply)
        {
            Changes.Add(request);
            return Refusal ?? apply();
        }

        private CustomFieldResult Create(CreateCustomFieldCommand create)
        {
            var field = new CustomField { Id = Id<CustomField>.New(), Name = create.Name, Type = create.Type, Position = Fields.Count, CreatedAt = DateTimeOffset.UnixEpoch };
            Fields.Add(new CustomFieldDefinition(field, []));
            return Done(field.Id, undoable: false);
        }

        private CustomFieldResult Delete(Id<CustomField> id)
        {
            Fields.RemoveAll(field => field.Field.Id == id);
            return Done(id, undoable: true);
        }

        private CustomFieldResult Reorder(IReadOnlyList<Id<CustomField>> ids)
        {
            var ordered = ids.Select(id => Fields.First(field => field.Field.Id == id)).ToList();
            Fields.Clear();
            Fields.AddRange(ordered);
            return Done(null, undoable: false);
        }
    }

    internal sealed class FakeDialogs : ICustomFieldDialogs
    {
        public List<CustomFieldQuestionViewModel> Questions { get; } = [];

        public bool Confirms { get; set; } = true;

        public UnsavedChangesChoice Unsaved { get; set; } = UnsavedChangesChoice.Stay;

        public int UnsavedAsked { get; private set; }

        public Task<bool> ConfirmAsync(CustomFieldQuestionViewModel question)
        {
            Questions.Add(question);
            return Task.FromResult(Confirms);
        }

        public Task<UnsavedChangesChoice> AskUnsavedAsync(string fieldName)
        {
            UnsavedAsked++;
            return Task.FromResult(Unsaved);
        }
    }
}
