using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Ui.Tests.Details;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;

namespace MediaFileClassifier.Ui.Tests.History;

public sealed class HistoryStagedChangesTests
{
    private readonly MetadataEditorSender sender = new();

    [Fact]
    public async Task Discard_DropsOnlyTheValuesOfTheRestore()
    {
        var editor = await Stage();

        editor.DiscardStaged([MetadataKey.Of(DescriptiveField.Title)]);

        Assert.False(editor.HasStaged([MetadataKey.Of(DescriptiveField.Title)]));
        Assert.True(editor.HasStaged([MetadataKey.Of(DescriptiveField.Description)]));
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task Save_WritesOnlyTheValuesOfTheRestore()
    {
        var editor = await Stage();

        Assert.True(await editor.SaveStagedAsync([MetadataKey.Of(DescriptiveField.Title)]));

        var edit = Assert.Single(Assert.Single(sender.Commands).Edits);
        Assert.Equal(DescriptiveField.Title, Assert.IsType<MetadataEdit.SetField>(edit).Field);
        Assert.True(editor.HasStaged([MetadataKey.Of(DescriptiveField.Description)]));
    }

    private async Task<MetadataEditorViewModel> Stage()
    {
        var editor = new MetadataEditorViewModel(sender, TestLocalizer.EnUs());
        await editor.LoadAsync(MetadataEditorTestData.ItemId);
        editor.Descriptive[0].Text = "Staged title";
        editor.Descriptive[1].Text = "Staged description";
        return editor;
    }
}
