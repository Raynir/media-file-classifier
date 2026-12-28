using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.Views.Details;

namespace MediaFileClassifier.Ui.Tests.Details;

/// <summary>
/// Tests for the hint in the tag boxes of the editor and the bulk edit when a typed tag was merged or renamed
/// (E07-S05).
/// </summary>
public sealed class TagHintTests
{
    private readonly MetadataEditorSender sender = new() { Rules = TagHintRules.PuppyIntoDog() };

    [Theory]
    [InlineData(null, "You merged puppy into hound.")]
    [InlineData(MetadataOperationKind.TagMerge, "You merged puppy into hound.")]
    [InlineData(MetadataOperationKind.TagRename, "You renamed puppy to hound.")]
    public async Task TypingARuledTag_HintsTheNewName(MetadataOperationKind? kind, string text)
    {
        sender.Rules = TagHintRules.Rules("puppy", "hound");
        if (kind is { } operation)
        {
            sender.Operations.Add(TagHintRules.Operation(operation, "puppy", "hound"));
        }

        var editor = await LoadedAsync();

        editor.AddTag("Puppy");
        await editor.HintLoading;

        var hint = Assert.IsType<TagHintViewModel>(editor.Hint);
        Assert.Equal(text.Replace("puppy", "Puppy", StringComparison.Ordinal), hint.Text);
        Assert.Equal(("Use hound", "Keep Puppy"), (hint.UseText, hint.KeepText));
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task ABlockedOrUnruledTag_GetsNoHint()
    {
        sender.Rules = new TagRuleSet([new TagRule(TagName.From("blur"), null, DateTimeOffset.UnixEpoch)]);
        var editor = await LoadedAsync();

        editor.AddTag("blur");
        await editor.HintLoading;
        Assert.Null(editor.Hint);

        editor.AddTag("sunset");
        await editor.HintLoading;
        Assert.Null(editor.Hint);
    }

    [Fact]
    public async Task Use_SwapsTheChipForTheNewName_AndKeepOnlyHides()
    {
        var editor = await LoadedAsync();
        editor.AddTag("puppy");
        await editor.HintLoading;

        editor.Hint!.UseCommand.Execute(null);

        Assert.Null(editor.Hint);
        Assert.DoesNotContain(editor.Tags, chip => chip.Text == "puppy");
        Assert.Single(editor.Tags, chip => chip.Text == "dog");

        editor.Cancel();
        editor.AddTag("puppy");
        await editor.HintLoading;
        editor.Hint!.KeepCommand.Execute(null);

        Assert.Null(editor.Hint);
        Assert.Contains(editor.Tags, chip => chip.Text == "puppy" && chip.Stage == TagStage.Added);
    }

    [Fact]
    public async Task GoingOn_HidesTheHint()
    {
        var editor = await LoadedAsync();

        async Task HintAsync()
        {
            editor.Cancel();
            editor.AddTag("puppy");
            await editor.HintLoading;
            Assert.NotNull(editor.Hint);
        }

        await HintAsync();
        editor.NewTagText = "s";
        Assert.Null(editor.Hint);

        await HintAsync();
        editor.AddTag("sunset");
        Assert.Null(editor.Hint);

        await HintAsync();
        editor.RemoveTag(editor.Tags.Single(chip => chip.Text == "puppy"));
        Assert.Null(editor.Hint);

        await HintAsync();
        editor.Cancel();
        Assert.Null(editor.Hint);
    }

    [Fact]
    public async Task AFailedLookup_LeavesTheTagAndShowsNoHint()
    {
        sender.RulesFailure = new InvalidOperationException("locked");
        var editor = await LoadedAsync();

        Assert.True(editor.AddTag("puppy"));
        await editor.HintLoading;

        Assert.Null(editor.Hint);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task BulkEdit_HintsForANewTag_AndUseSwapsIt()
    {
        var bulk = new BulkEditorSender { Rules = TagHintRules.PuppyIntoDog() };
        var editor = new BulkEditorViewModel(bulk, TestLocalizer.EnUs());
        await editor.LoadAsync([Id<MediaItem>.New(), Id<MediaItem>.New()]);

        editor.AddTag("puppy");
        await editor.HintLoading;
        Assert.Equal("You merged puppy into dog.", editor.Hint?.Text);

        editor.Hint!.UseCommand.Execute(null);

        Assert.Null(editor.Hint);
        Assert.DoesNotContain(editor.Tags, chip => chip.Text == "puppy");
        Assert.Contains(editor.Tags, chip => chip.Text == "dog" && chip.Stage == TagStage.Added);
    }

    [Fact]
    public Task TheView_ShowsTheHint_AndItsButtonReturnsTheFocusToTheTagBox() => TestApp.RunAsync(async () =>
    {
        var editor = await LoadedAsync();
        var view = new MetadataEditorView { DataContext = editor };
        var window = new Window { Width = 400, Height = 900, Content = view };
        window.Show();
        var input = view.FindControl<AutoCompleteBox>("TagInput")!;
        input.Focus();

        editor.AddTag("puppy");
        await editor.HintLoading;
        Dispatcher.UIThread.RunJobs();

        var use = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "UseHint");
        Assert.True(use.IsEffectivelyVisible);
        Assert.Equal("Use dog", use.Content);

        use.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(editor.Hint);

        Assert.True(input.IsKeyboardFocusWithin);
        window.Close();
    });

    private async Task<MetadataEditorViewModel> LoadedAsync()
    {
        var editor = new MetadataEditorViewModel(sender, TestLocalizer.EnUs());
        await editor.LoadAsync(Id<MediaItem>.New());
        return editor;
    }

    [Fact]
    public async Task AnUndoneRename_IsNotWhatTheHintTellsOf()
    {
        sender.Rules = TagHintRules.Rules("puppy", "hound");
        sender.Operations.Add(TagHintRules.Operation(MetadataOperationKind.TagRename, "puppy", "dog") with { State = TagOperationState.Undone });
        var editor = await LoadedAsync();

        editor.AddTag("puppy");
        await editor.HintLoading;

        Assert.Equal("You merged puppy into hound.", editor.Hint?.Text);
    }
}
