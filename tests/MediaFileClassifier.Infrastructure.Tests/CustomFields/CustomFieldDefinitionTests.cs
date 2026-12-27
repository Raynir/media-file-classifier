using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.CustomFields;
using MediaFileClassifier.UseCases.CustomFields.CreateCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFields;
using MediaFileClassifier.UseCases.CustomFields.ReorderCustomFields;
using MediaFileClassifier.UseCases.CustomFields.UndoCustomFieldOperation;
using MediaFileClassifier.UseCases.CustomFields.UpdateCustomField;
using MediaFileClassifier.UseCases.LibraryPackages;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Infrastructure.Tests.CustomFields;

public sealed class CustomFieldDefinitionTests : CustomFieldTestBase
{
    [Theory]
    [InlineData(CustomFieldType.Text, null, 0)]
    [InlineData(CustomFieldType.Number, "km", 0)]
    [InlineData(CustomFieldType.Date, null, 0)]
    [InlineData(CustomFieldType.Choice, null, 2)]
    [InlineData(CustomFieldType.Rating, null, 0)]
    public async Task Create_EachType_IsStored(CustomFieldType type, string? unit, int choices)
    {
        // The unit and the choices are given for every type, and kept only where they belong.
        var result = await SendAsync(new CreateCustomFieldCommand(" My field ", type, " km ", ["Wedding", " Birthday "]));

        await Bed.Library.ReopenAsync();
        var field = Assert.Single(await Fields.GetAllAsync(cancellationToken: Token));
        Assert.Equal((result.FieldId, "My field", type, unit), (field.Field.Id, field.Field.Name, field.Field.Type, field.Field.Unit));
        Assert.Equal(new[] { "Wedding", "Birthday" }.Take(choices), field.Choices.Select(choice => choice.Name));
    }

    [Theory]
    [InlineData("  ", CustomFieldErrorCode.NameEmpty)]
    [InlineData("a,b", CustomFieldErrorCode.NameInvalidCharacter)]
    [InlineData("a:b", CustomFieldErrorCode.NameInvalidCharacter)]
    [InlineData("a\nb", CustomFieldErrorCode.NameInvalidCharacter)]
    [InlineData("notes", CustomFieldErrorCode.NameBuiltIn)]
    [InlineData("OCR text", CustomFieldErrorCode.NameBuiltIn)]
    [InlineData("Tags", CustomFieldErrorCode.NameBuiltIn)]
    [InlineData("СОБЫТИЕ", CustomFieldErrorCode.NameTaken)]
    [InlineData("123456789012345678901234567890123456789012345678901", CustomFieldErrorCode.NameTooLong)]
    public async Task Create_WrongName_IsRefused(string name, CustomFieldErrorCode error)
    {
        await CreateAsync("Событие", CustomFieldType.Text);

        Assert.Equal(error, (await SendAsync(new CreateCustomFieldCommand(name, CustomFieldType.Text))).Error);
        Assert.Equal(["Событие"], await NamesAsync());
    }

    [Fact]
    public async Task Create_WrongUnitOrChoices_IsRefused()
    {
        async Task<CustomFieldErrorCode?> Create(CustomFieldType type, string? unit, params string[] choices) =>
            (await SendAsync(new CreateCustomFieldCommand("Field", type, unit, choices))).Error;

        Assert.Equal(CustomFieldErrorCode.UnitTooLong, await Create(CustomFieldType.Number, "12345678901"));
        Assert.Equal(CustomFieldErrorCode.ChoiceEmpty, await Create(CustomFieldType.Choice, null, "a", " "));
        Assert.Equal(CustomFieldErrorCode.ChoiceTaken, await Create(CustomFieldType.Choice, null, "a", "A"));
        Assert.Equal(CustomFieldErrorCode.ChoiceTooLong, await Create(CustomFieldType.Choice, null, new string('x', 101)));
        Assert.Equal(CustomFieldErrorCode.ChoiceInvalidCharacter, await Create(CustomFieldType.Choice, null, "a\tb"));
        Assert.Equal(CustomFieldErrorCode.TooManyChoices, await Create(CustomFieldType.Choice, null, [.. Enumerable.Range(0, 201).Select(i => $"c{i}")]));
    }

    [Fact]
    public async Task Create_MoreThan50Fields_IsRefused()
    {
        for (var i = 0; i < CustomFieldLimits.Fields; i++)
        {
            await CreateAsync($"Field {i}", CustomFieldType.Text);
        }

        Assert.Equal(CustomFieldErrorCode.TooManyFields, (await SendAsync(new CreateCustomFieldCommand("One more", CustomFieldType.Text))).Error);
    }

    [Fact]
    public async Task Change_WhileAnImportRuns_IsRefused()
    {
        Bed.Services.GetRequiredService<PackageImports>().Report(new PackageImportProgress(default));

        Assert.Equal(CustomFieldErrorCode.ImportRunning, (await SendAsync(new CreateCustomFieldCommand("Event", CustomFieldType.Text))).Error);
    }

    [Fact]
    public async Task Reorder_PutsTheNamedFirst_AndNewFieldsLast()
    {
        var a = await CreateAsync("A", CustomFieldType.Text);
        await CreateAsync("B", CustomFieldType.Text);
        var c = await CreateAsync("C", CustomFieldType.Text);

        await SendAsync(new ReorderCustomFieldsCommand([c, a, Id<CustomField>.New()]));
        await CreateAsync("D", CustomFieldType.Text);

        Assert.Equal(["C", "A", "B", "D"], await NamesAsync());
    }

    [Fact]
    public async Task Update_RenamesTheField_AndSwapsChoices()
    {
        var id = await CreateAsync("Event", CustomFieldType.Choice, "Wedding", "Birthday", "Other");
        var choices = (await FieldAsync(id)).Choices;

        var result = await SendAsync(new UpdateCustomFieldCommand(new CustomFieldUpdate(
            id, "event", CustomFieldType.Choice, null, [new(choices[1].Id, "Wedding"), new(null, "Trip"), new(choices[0].Id, "Birthday")])));

        Assert.Null(result.Error);
        Assert.Null(result.OperationId);
        var field = await FieldAsync(id);
        Assert.Equal("event", field.Field.Name);
        Assert.Equal(["Wedding", "Trip", "Birthday", "Other"], field.Choices.Select(choice => choice.Name));
        Assert.Equal(choices[1].Id, field.Choices[0].Id);
    }

    [Fact]
    public async Task Update_ToANameOrChoiceInUse_ChangesNothing()
    {
        await CreateAsync("Place", CustomFieldType.Text);
        var id = await CreateAsync("Event", CustomFieldType.Choice, "Wedding", "Birthday");
        var first = (await FieldAsync(id)).Choices[0];

        Assert.Equal(CustomFieldErrorCode.NameTaken, (await SendAsync(new UpdateCustomFieldCommand(new(id, "PLACE", CustomFieldType.Choice, null, [])))).Error);

        // The choice that isn't named counts too.
        Assert.Equal(CustomFieldErrorCode.ChoiceTaken, (await SendAsync(new UpdateCustomFieldCommand(new(id, "Event", CustomFieldType.Choice, null, [new(first.Id, "birthday")])))).Error);
        Assert.Equal(CustomFieldErrorCode.NotFound, (await SendAsync(new UpdateCustomFieldCommand(new(Id<CustomField>.New(), "X", CustomFieldType.Text, null, [])))).Error);
        Assert.Equal(["Wedding", "Birthday"], (await FieldAsync(id)).Choices.Select(choice => choice.Name));
    }

    [Fact]
    public async Task Delete_UnusedField_CanBeUndone_AndGetsAnotherNameIfItsIsTaken()
    {
        var id = await CreateAsync("Event", CustomFieldType.Choice, "Wedding");
        var deleted = await SendAsync(new DeleteCustomFieldCommand(id));
        await CreateAsync("Event", CustomFieldType.Text);
        await CreateAsync("Event (restored)", CustomFieldType.Text);

        var view = await SendAsync(new GetCustomFieldsQuery(IncludeUsage: true));
        Assert.Equal((id, deleted.OperationId, 0), (view.Deleted.Single().Field.Id, view.Deleted.Single().OperationId, view.Deleted.Single().ItemCount));

        var undone = await SendAsync(new UndoCustomFieldOperationCommand(deleted.OperationId!.Value));

        Assert.Null(undone.Error);
        var field = await FieldAsync(id);
        Assert.Equal("Event (restored 2)", field.Field.Name);
        Assert.Equal("Wedding", Assert.Single(field.Choices).Name);
        Assert.Empty((await SendAsync(new GetCustomFieldsQuery(IncludeUsage: true))).Deleted);
        Assert.Equal(CustomFieldErrorCode.NotFound, (await SendAsync(new UndoCustomFieldOperationCommand(deleted.OperationId!.Value))).Error);
    }

    [Fact]
    public async Task UndoOfADeletion_MayGoPast50Fields()
    {
        var deleted = await CreateAsync("Deleted", CustomFieldType.Text);
        for (var number = 1; number < CustomFieldLimits.Fields; number++)
        {
            await CreateAsync($"Field {number}", CustomFieldType.Text);
        }

        var deletion = await SendAsync(new DeleteCustomFieldCommand(deleted));
        await CreateAsync("Last", CustomFieldType.Text);

        var undone = await SendAsync(new UndoCustomFieldOperationCommand(deletion.OperationId!.Value));

        Assert.Null(undone.Error);
        Assert.Equal(CustomFieldLimits.Fields + 1, (await NamesAsync()).Length);
        Assert.Equal(CustomFieldErrorCode.TooManyFields, (await SendAsync(new CreateCustomFieldCommand("More", CustomFieldType.Text))).Error);
    }
}
