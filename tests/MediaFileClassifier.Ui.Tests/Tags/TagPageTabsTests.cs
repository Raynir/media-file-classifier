using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.Ui.ViewModels.Tags;
using MediaFileClassifier.Ui.Views.Tags;
using MediaFileClassifier.UseCases.Tags.ChangeTagRules;
using MediaFileClassifier.UseCases.Tags.ResumeTagOperation;
using MediaFileClassifier.UseCases.Tags.StartTagOperation;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Tags;

/// <summary>
/// The Rules and Changes tabs of the Tags page (MFC-500, E07-S05 design, sections 6 and 7).
/// </summary>
public class TagPageTabsTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public Task TabHeaders_CountTheTagsAndTheOldNames() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Rules.AddRange([Rule("puppy", "dog"), Rule("doggy", "dog"), Rule("blurry", null)]);
        await bed.ShowAsync();

        Assert.Equal("Tags 2", bed.Model.TagsTabText);
        Assert.Equal("Rules 3", bed.Model.RulesTabText);
        Assert.Equal(TagPageTab.Tags, bed.Model.SelectedTab);
    });

    [Fact]
    public Task Rules_AreGroupedByTarget_AndFindMatchesEitherName() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Rules.AddRange([Rule("puppy", "dog"), Rule("doggy", "dog", 1), Rule("blurry", null)]);
        await bed.ShowAsync();
        var rules = bed.Model.Rules;

        var merged = Assert.Single(rules.Merged);
        Assert.Equal("doggy, puppy → dog", merged.Text);
        Assert.Equal("doggy and puppy become dog", merged.AutomationName);
        Assert.Equal("Remove rule for doggy and puppy", merged.ButtonName);
        Assert.Equal("Unblock blurry", Assert.Single(rules.Blocked).ButtonName);

        rules.SearchText = "dog";
        Assert.Single(rules.Merged);
        Assert.Empty(rules.Blocked);

        rules.SearchText = "cat";
        Assert.True(rules.IsNothingFound);
        Assert.Equal("No rule matches \"cat\".", rules.NothingFoundText);
        rules.ClearSearchCommand.Execute(null);
        Assert.False(rules.IsNothingFound);
    });

    [Fact]
    public Task NoRules_AndAFailedRead_AreSaid() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        Assert.True(bed.Model.Rules.HasNoRules);
        Assert.Equal("Rules 0", bed.Model.RulesTabText);

        bed.Sender.RulesError = new IOException("locked");
        await bed.Model.Rules.LoadAsync();
        Assert.True(bed.Model.Rules.HasFailed);
        Assert.False(bed.Model.Rules.HasNoRules);
        Assert.Equal("Rules", bed.Model.RulesTabText);

        bed.Sender.RulesError = null;
        await bed.Model.Rules.RetryCommand.ExecuteAsync(null);
        Assert.False(bed.Model.Rules.HasFailed);
    });

    [Fact]
    public Task RemovingARule_IsToldWithAnUndo() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Rules.Add(Rule("puppy", "dog"));
        await bed.ShowAsync();

        await bed.Model.Rules.RemoveCommand.ExecuteAsync(bed.Model.Rules.Merged[0]);

        Assert.Empty(bed.Model.Rules.Merged);
        var toast = Assert.Single(bed.Notifications.Shown);
        Assert.Equal("Rule removed.", toast.Message);
        await toast.Action!.Run!();
        var revert = Assert.IsType<RevertTagRulesCommand>(bed.Sender.Sent[^1]);
        Assert.Equal("puppy", Assert.Single(revert.Changes).Source.Value);
    });

    [Theory]
    [InlineData(false, "kitty", "cat", "Add rule")]
    [InlineData(true, "kitty", null, "Block")]
    public Task ARuleForAnUnusedTag_IsAddedWithoutChangingItems(bool block, string tag, string? target, string button) => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Dialogs.Answer = dialog =>
        {
            var add = (AddTagRuleDialogViewModel)dialog;
            Assert.False(add.ConfirmCommand.CanExecute(null));
            add.TagText = tag;
            add.TargetText = target;
            Assert.True(add.ConfirmCommand.CanExecute(null));
            Assert.Null(add.UsesText);
            Assert.Equal(button, add.ConfirmText);
            return true;
        };

        await (block ? bed.Model.Rules.BlockTagCommand : bed.Model.Rules.AddMergeRuleCommand).ExecuteAsync(null);

        var added = Assert.IsType<AddTagRuleCommand>(Assert.Single(bed.Sender.Sent));
        Assert.Equal((tag, target), (added.Source, added.Target));
    });

    [Fact]
    public Task AMergeRuleForAUsedTag_MergesIt_IntoTheExistingSpelling() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Dialogs.Answer = dialog =>
        {
            var add = (AddTagRuleDialogViewModel)dialog;
            add.TagText = "PUPPY";
            add.TargetText = "Dog";
            Assert.Equal("\"puppy\" is on 3 items, which will change.", add.UsesText);
            Assert.Equal("Merge", add.ConfirmText);
            return true;
        };

        await bed.Model.Rules.AddMergeRuleCommand.ExecuteAsync(null);

        var merge = Assert.IsType<MergeTagsCommand>(Assert.Single(bed.Sender.Sent));
        Assert.Equal("puppy", Assert.Single(merge.Sources).Value);
        Assert.Equal("dog", merge.Target);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task BlockingAUsedTag_AsksWithTheDeleteDialog(bool confirm) => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Sender.Usage = new(new TagCounts(3, 0, 3, 0), []);
        bed.Dialogs.Answer = dialog =>
        {
            if (dialog is AddTagRuleDialogViewModel add)
            {
                add.TagText = "puppy";
                Assert.Equal("Continue…", add.ConfirmText);
                return true;
            }

            // Ticked here even though only the user added the tag, since blocking was asked for.
            Assert.True(Assert.IsType<DeleteTagsDialogViewModel>(dialog).Block);
            return confirm;
        };

        await bed.Model.Rules.BlockTagCommand.ExecuteAsync(null);

        Assert.Equal(2, bed.Dialogs.Shown.Count);
        if (confirm)
        {
            Assert.True(Assert.IsType<DeleteTagsCommand>(Assert.Single(bed.Sender.Sent)).Block);
        }
        else
        {
            Assert.Empty(bed.Sender.Sent);
        }
    });

    [Theory]
    [InlineData(TagOperationState.Completed, "merged", "418 items", false, true)]
    [InlineData(TagOperationState.Undone, "undone", "418 items", false, false)]
    [InlineData(TagOperationState.Stopped, "stopped, 418 of 900", "", true, true)]
    [InlineData(TagOperationState.Failed, "failed, 418 of 900", "", true, true)]
    [InlineData(TagOperationState.UndoStopped, "undo stopped", "", false, true)]
    [InlineData(TagOperationState.Running, "running, 418 of 900", "", false, false)]
    [InlineData(TagOperationState.Undoing, "undoing, 100 of 418", "", false, false)]
    public Task AChange_ShowsItsStateAndButtons(TagOperationState state, string text, string items, bool canContinue, bool canUndo) =>
        TestApp.RunAsync(async () =>
        {
            using var bed = Bed();
            bed.Sender.Operations.Add(Change(state));
            await bed.ShowAsync();

            var row = Assert.Single(bed.Model.Changes.Rows);
            Assert.Equal("puppy → dog", row.Title);
            Assert.Equal((text, items), (row.StateText, row.ItemsText));
            Assert.Equal((canContinue, canUndo), (row.CanContinue, row.CanUndo));
        });

    [Fact]
    public Task Changes_HaveAccessibleNames_AndKeepTheirRowsWhileTheyRun() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        Assert.True(bed.Model.Changes.HasNoChanges);

        var running = Change(TagOperationState.Running);
        bed.Sender.Operations.Add(running);
        await bed.RefreshAsync();
        var row = Assert.Single(bed.Model.Changes.Rows);
        Assert.StartsWith("merging puppy into dog, running, 418 of 900, ", row.AutomationName, StringComparison.Ordinal);

        bed.Sender.Operations[0] = running with { State = TagOperationState.Completed, ChangedAt = bed.Clock.GetUtcNow() };
        bed.Sender.Operations.Insert(0, Change(TagOperationState.Completed) with { Kind = MetadataOperationKind.TagDelete, Target = null });
        await bed.RefreshAsync();

        Assert.Equal(2, bed.Model.Changes.Rows.Count);
        Assert.Same(row, bed.Model.Changes.Rows[1]);
        Assert.StartsWith("puppy merged into dog, 418 items, today ", row.AutomationName, StringComparison.Ordinal);
        Assert.Equal("Undo merging puppy into dog", row.UndoName);
        Assert.StartsWith("puppy deleted, 418 items, ", bed.Model.Changes.Rows[0].AutomationName, StringComparison.Ordinal);
    });

    [Fact]
    public Task ComingBackToChanges_DropsWhatTheHistoryNoLongerHas_AndSaysHowLongItIsKept() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Operations.Add(Change(TagOperationState.Completed));
        await bed.ShowAsync();
        bed.Model.SelectedTab = TagPageTab.Changes;
        await bed.Model.ChangesLoading;
        Assert.Single(bed.Model.Changes.Rows);
        Assert.Equal("Changes are kept for 1 year, like the edit history.", bed.Model.Changes.KeptText);

        // Clearing the history sends no notification.
        bed.Model.SelectedTab = TagPageTab.Tags;
        bed.Sender.Operations.Clear();
        bed.Sender.Retention = HistoryRetention.Forever;
        bed.Model.SelectedTab = TagPageTab.Changes;
        await bed.Model.ChangesLoading;

        Assert.Empty(bed.Model.Changes.Rows);
        Assert.True(bed.Model.Changes.HasNoChanges);
        Assert.Equal("Changes are kept forever, like the edit history.", bed.Model.Changes.KeptText);
    });

    [Theory]
    [InlineData(HistoryRetention.ThirtyDays, "30 days")]
    [InlineData(HistoryRetention.NinetyDays, "90 days")]
    [InlineData(HistoryRetention.TwoYears, "2 years")]
    public Task TheKeptSentence_FollowsTheLibrarysSetting(HistoryRetention retention, string period) => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Retention = retention;
        await bed.ShowAsync();
        await bed.Model.ChangesLoading;

        Assert.Equal($"Changes are kept for {period}, like the edit history.", bed.Model.Changes.KeptText);
    });

    [Fact]
    public Task ContinueAndUndo_OnAStoppedChange_StartIt_AndUndoAsksFirst() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Operations.Add(Change(TagOperationState.Stopped));
        await bed.ShowAsync();
        var row = bed.Model.Changes.Rows[0];

        await bed.Model.Changes.ContinueCommand.ExecuteAsync(row);
        Assert.IsType<ContinueTagOperationCommand>(Assert.Single(bed.Sender.Sent));

        await bed.Model.Changes.UndoCommand.ExecuteAsync(row);
        Assert.IsType<UndoTagDialogViewModel>(Assert.Single(bed.Dialogs.Shown));
        Assert.IsType<UndoTagOperationCommand>(bed.Sender.Sent[^1]);
    });

    [Fact]
    public Task TheFinishedToast_CanShowTheChange() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        var running = Change(TagOperationState.Running);
        bed.Sender.Operations.Add(running);
        await bed.RefreshAsync();
        bed.Sender.Operations[0] = running with { State = TagOperationState.Completed };
        await bed.RefreshAsync();

        var second = Assert.Single(bed.Notifications.Shown).SecondAction!;
        Assert.Equal("Show in Changes", second.Label);
        await second.Run!();

        Assert.Equal(1, bed.Navigator.ChangesShown);
    });

    [Fact]
    public async Task ShowChanges_WithTheAppsServices_OpensTheTagsPageOnChanges()
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var pages = app.Services.GetRequiredService<BrowserPages>();

            app.Services.GetRequiredService<ITagItemsNavigator>().ShowChanges();
            Dispatcher.UIThread.RunJobs();

            Assert.True(pages.IsTagsShown);
            var tags = app.Services.GetRequiredService<TagsViewModel>();
            Assert.Equal(TagPageTab.Changes, tags.SelectedTab);

            // On the open page, going there again leaves what was typed.
            tags.SearchText = "pup";
            app.Services.GetRequiredService<ITagItemsNavigator>().ShowChanges();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("pup", tags.SearchText);
        });
    }

    [Fact]
    public Task TheTabs_ShowTheirViews() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Rules.Add(Rule("puppy", "dog"));
        bed.Sender.Operations.Add(Change(TagOperationState.Stopped));
        await bed.ShowAsync();

        bed.Model.SelectedTab = TagPageTab.Rules;
        Dispatcher.UIThread.RunJobs();
        bed.Window.UpdateLayout();
        var rules = bed.View.GetVisualDescendants().OfType<TagRulesView>().Single();
        Assert.Contains(rules.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Remove"));

        bed.Model.SelectedTab = TagPageTab.Changes;
        Dispatcher.UIThread.RunJobs();
        bed.Window.UpdateLayout();
        var changes = bed.View.GetVisualDescendants().OfType<TagChangesView>().Single();
        var buttons = changes.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.Command is not null).ToList();
        Assert.Equal(["Continue", "Undo"], buttons.Select(button => button.Content as string));
    });

    private static TagOperationBed Bed() => new(
        new TagUsage(TagName.From("dog"), "собака", new TagCounts(10, 10, 0, 0)),
        new TagUsage(TagName.From("puppy"), null, new TagCounts(3, 3, 0, 0)));

    private static TagRule Rule(string source, string? target, int days = 0) =>
        new(TagName.From(source), target is null ? null : TagName.From(target), Day.AddDays(days));

    private static TagOperation Change(TagOperationState state) =>
        TagOperationBed.Operation(MetadataOperationKind.TagMerge, state, "dog", "puppy") with
        {
            ChangedItems = 418,
            RestoredItems = 100,
            TotalItems = 900,
        };

    [Fact]
    public Task ARuleAskedBeforeTheTagsAreRead_StillSeesWhatUsesTheTag() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        string? uses = null;
        bed.Dialogs.Answer = dialog =>
        {
            var add = (AddTagRuleDialogViewModel)dialog;
            add.TagText = "puppy";
            add.TargetText = "dog";
            uses = add.UsesText;
            return false;
        };

        await bed.Model.Rules.AddMergeRuleCommand.ExecuteAsync(null);

        Assert.Equal("\"puppy\" is on 3 items, which will change.", uses);
    });

    [Fact]
    public Task UndoOfARemovedRule_DoesNothingInAnotherLibrary() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Rules.Add(Rule("puppy", "dog"));
        await bed.ShowAsync();
        await bed.Model.Rules.RemoveCommand.ExecuteAsync(bed.Model.Rules.Merged[0]);
        var toast = Assert.Single(bed.Notifications.Shown);

        await bed.Session.SetCurrentAsync(null);
        await toast.Action!.Run!();

        Assert.IsType<RemoveTagRulesCommand>(Assert.Single(bed.Sender.Sent));
    });
}
