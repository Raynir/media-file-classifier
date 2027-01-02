using Avalonia.Headless;
using MediaFileClassifier.Ui.Tests.Shortcuts;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Text;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Review.CompareRuns;
using ComparisonView = MediaFileClassifier.Ui.Views.Review.RunComparisonView;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// Tests for <see cref="RunComparisonViewModel"/> (E08-S06-T01): every field type is compared correctly — text fields
/// with word differences, list fields and tags with +/− entries — the Your value column with its pill, a previous run
/// that wasn't kept, the unchanged rows and the no-differences state.
/// </summary>
public sealed class RunComparisonViewModelTests
{
    [Fact]
    public async Task TextField_StrikesRemovedWordsInPrevious_AndUnderlinesInsertedWordsInNew()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Description, FieldValue.FromText("A red car parked outside"))]);
        runs.Apply([(DescriptiveField.Description, FieldValue.FromText("A blue car parked outside"))]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.Equal("Description", row.Label);
        Assert.Equal(
            [new DiffSegment("A", DiffKind.Same), new DiffSegment("red", DiffKind.Removed), new DiffSegment("car parked outside", DiffKind.Same)],
            row.Previous.Segments);
        Assert.Equal(
            [new DiffSegment("A", DiffKind.Same), new DiffSegment("blue", DiffKind.Inserted), new DiffSegment("car parked outside", DiffKind.Same)],
            row.New.Segments);
        Assert.True(row.Previous.IsText);
        Assert.Equal("Description, changed. Previous: A red car parked outside. New: A blue car parked outside.", row.AccessibleName);
    }

    [Fact]
    public async Task TextField_MissingOnOneSide_ShowsADash_AndMarksTheWholeOtherValue()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Description, FieldValue.FromText("Same"))]);
        runs.Apply([(DescriptiveField.Description, FieldValue.FromText("Same")), (DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.Equal("Title", row.Label);
        Assert.Equal("—", row.Previous.Placeholder);
        Assert.Equal([new DiffSegment("Beach day", DiffKind.Inserted)], row.New.Segments);
    }

    [Fact]
    public async Task ListField_MarksEntriesTheNewRunAdded_AndOnesItDropped()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Objects, FieldValue.FromList(["person", "sea"]))]);
        runs.Apply([(DescriptiveField.Objects, FieldValue.FromList(["person", "dog"]))]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.Equal("Objects", row.Label);
        Assert.True(row.Previous.IsChips);
        Assert.Equal([("person", DiffKind.Same), ("−sea", DiffKind.Removed)], row.Previous.Chips.Select(chip => (chip.Text, chip.Kind)));
        Assert.Equal([("person", DiffKind.Same), ("+dog", DiffKind.Inserted)], row.New.Chips.Select(chip => (chip.Text, chip.Kind)));
    }

    [Fact]
    public async Task Tags_ShowUnchangedThenAddedAndRemovedChips_AndAUserOwnedTagIsNeutral()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["beach", "sea", "sunset"]);
        runs.Metadata.AddTag(TagName.From("sunset"), runs.Tick());
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["beach", "dog"]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.Equal("Tags", row.Label);
        Assert.Equal(["beach", "sea", "sunset"], row.Previous.Chips.Select(chip => chip.Text));
        Assert.Equal(["beach", "+dog", "−sea", "−sunset"], row.New.Chips.Select(chip => chip.Text));
        Assert.Equal([DiffKind.Same, DiffKind.Inserted, DiffKind.Removed, DiffKind.Removed], row.New.Chips.Select(chip => chip.Kind));
        var yours = row.New.Chips.Single(chip => chip.Text == "−sunset");
        Assert.True(yours.IsNeutral);
        Assert.Equal("Already yours", yours.Tip);
        Assert.False(row.New.Chips.Single(chip => chip.Text == "+dog").IsNeutral);
        Assert.Equal(3, row.TagChanges.Count);
    }

    [Fact]
    public async Task UserColumn_IsShownWithTheEditedPill_WhenAFieldHasAUserValue()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        runs.Metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Sunny day"), runs.Tick());
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        Assert.True(model.ShowsUserColumn);
        var row = Assert.Single(model.ChangedRows);
        Assert.True(row.ShowsUserColumn);
        Assert.True(row.IsEdited);
        Assert.False(row.IsAccepted);
        Assert.Equal("Sunny day", row.User.Text);
        Assert.Equal("Title, changed. Previous: Beach. New: Beach day. Your value: Sunny day, edited", row.AccessibleName);
    }

    [Fact]
    public async Task UserColumn_ShowsTheAcceptedPill_ForAnAcceptedValue()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        runs.Metadata.AcceptAiValue(DescriptiveField.Title, runs.Tick());
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.True(row.IsAccepted);
        Assert.False(row.IsEdited);
        Assert.Equal("Beach", row.User.Text);
    }

    [Fact]
    public async Task UserColumn_IsHidden_AndCellsShowADash_WithoutUserValues()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        Assert.False(model.ShowsUserColumn);
        var row = Assert.Single(model.ChangedRows);
        Assert.False(row.ShowsUserColumn);
        Assert.Equal("—", row.User.Placeholder);
        Assert.False(row.IsEdited || row.IsAccepted);
    }

    [Fact]
    public async Task PreviousRunNotKept_ReadsNotKept_AndTheRowNamesItsOwnRunsInTheTooltip()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.OcrText, FieldValue.FromText("EXIT"))], analyzer: AnalyzerKeys.Ocr, retained: 0);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        Assert.Equal("Previous run: llava · " + Ui.Localization.Format.Date(runs.Previous!.CompletedAt!.Value), model.PreviousRunText);
        Assert.StartsWith("New run: llava · ", model.NewRunText, StringComparison.Ordinal);
        Assert.Null(Assert.Single(model.ChangedRows).RunsTip);
        var ocr = Assert.Single(model.UnchangedRows);
        Assert.Equal("Text in the image (OCR)", ocr.Label);
        Assert.Equal("Not kept", ocr.Previous.Placeholder);
        Assert.Equal([new DiffSegment("EXIT", DiffKind.Same)], ocr.New.Segments);
        Assert.Contains("Previous run: Not kept", ocr.RunsTip, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnchangedFields_CollapseBehindTheirCount_AndExpandUntinted()
    {
        var runs = new Runs();
        (DescriptiveField, FieldValue)[] same = [(DescriptiveField.Summary, FieldValue.FromText("Calm")), (DescriptiveField.Scenes, FieldValue.FromList(["beach"]))];
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach")), .. same]);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day")), .. same]);

        var model = await runs.OpenAsync();

        Assert.Single(model.ChangedRows);
        Assert.Equal(["Summary", "Scenes"], model.UnchangedRows.Select(row => row.Label));
        Assert.All(model.UnchangedRows, row => Assert.False(row.IsChanged));
        Assert.Equal([new DiffSegment("Calm", DiffKind.Same)], model.UnchangedRows[0].Previous.Segments);
        Assert.Equal("2 fields unchanged", model.UnchangedText);
        Assert.False(model.IsUnchangedExpanded);

        model.ToggleUnchangedCommand.Execute(null);

        Assert.True(model.IsUnchangedExpanded);
    }

    [Fact]
    public async Task RunsThatAgree_ShowTheNoDifferencesState_AndTheLinkBackCloses()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["beach"]);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["beach"]);
        var closed = 0;

        var model = await runs.OpenAsync(() => closed++);

        Assert.True(model.IsNoDifferences);
        Assert.False(model.HasDifferences);
        Assert.Empty(model.ChangedRows);
        Assert.Equal(["Title", "Tags"], model.UnchangedRows.Select(row => row.Label));

        model.CloseCommand.Execute(null);

        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task ItemWithoutAiRuns_SaysSo()
    {
        var runs = new Runs();

        var model = await runs.OpenAsync();

        Assert.False(model.IsNoDifferences);
        Assert.Equal("This item has no AI results to compare.", model.Message);
    }

    [Fact]
    public async Task Radios_OfferOnlyTheRowsResolutions_NothingPreselected()
    {
        var runs = new Runs();
        runs.Apply([Text(DescriptiveField.Title, "Beach"), Text(DescriptiveField.Description, "Sea"), Text(DescriptiveField.Summary, "Calm")]);
        runs.Metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Sunny day"), runs.Tick());
        runs.Metadata.AcceptAiValue(DescriptiveField.Description, runs.Tick());
        runs.Apply([Text(DescriptiveField.Title, "Beach day"), Text(DescriptiveField.Description, "Sea view"), Text(DescriptiveField.Summary, "Calm")]);

        var model = await runs.OpenAsync();

        var rows = model.ChangedRows.ToDictionary(row => row.Label);
        Assert.Equal([FieldResolution.AcceptNew, FieldResolution.KeepCurrent, FieldResolution.RestorePrevious], rows["Title"].Options.Select(option => option.Resolution));
        Assert.Equal(["Accept new for Title", "Keep current for Title", "Restore previous for Title"], rows["Title"].Options.Select(option => option.AccessibleName));
        Assert.False(rows["Title"].ShowsKeepNote);

        // The accepted value is the previous one, so there is nothing to restore: the note says the value stays.
        Assert.Equal([FieldResolution.AcceptNew, FieldResolution.KeepCurrent], rows["Description"].Options.Select(option => option.Resolution));
        Assert.True(rows["Description"].ShowsKeepNote);
        Assert.All(model.ChangedRows.SelectMany(row => row.Options), option => Assert.False(option.IsChecked));
        Assert.All(model.UnchangedRows, row => Assert.False(row.IsDecidable));
        Assert.Null(rows["Title"].Choice);
    }

    [Theory]
    [InlineData(FieldResolution.AcceptNew)]
    [InlineData(FieldResolution.KeepCurrent)]
    [InlineData(FieldResolution.RestorePrevious)]
    public async Task EachFieldResolution_SendsItsEdit(FieldResolution resolution)
    {
        var runs = EditedTitle();
        var model = await runs.OpenAsync();

        Assert.True(Assert.Single(model.ChangedRows).Choose(resolution));
        await model.ApplyCommand.ExecuteAsync(null);

        var sent = Assert.Single(runs.Sent);
        Assert.Equal([runs.ItemId], sent.ItemIds);
        MetadataEdit expected = resolution switch
        {
            FieldResolution.AcceptNew => new MetadataEdit.AcceptRunValue(DescriptiveField.Title, runs.Latest!.Id),
            FieldResolution.RestorePrevious => new MetadataEdit.AcceptRunValue(DescriptiveField.Title, runs.Previous!.Id),
            _ => new MetadataEdit.DismissFieldSuggestion(DescriptiveField.Title),
        };
        Assert.Equal([expected], sent.Edits);
    }

    [Fact]
    public async Task EachTagChoice_SendsItsEdit()
    {
        var runs = new Runs();
        runs.Apply([Text(DescriptiveField.Title, "Beach")], ["sea", "sand"]);
        runs.Apply([Text(DescriptiveField.Title, "Beach")], ["dog", "cat"]);
        var model = await runs.OpenAsync();
        var chips = Assert.Single(model.ChangedRows).New.Chips.ToDictionary(chip => chip.Text);
        Assert.Equal(["✓ add", "✕ dismiss"], new[] { chips["+dog"].AcceptLabel, chips["+dog"].DismissLabel });
        Assert.Equal(["✓ remove", "✕ keep"], new[] { chips["−sea"].AcceptLabel, chips["−sea"].DismissLabel });

        chips["+dog"].IsAccepted = true;
        chips["+cat"].IsDismissed = true;
        chips["−sea"].IsDismissed = true;
        await model.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(
            [
                new MetadataEdit.RejectTag(TagName.From("cat")),
                new MetadataEdit.AcceptRunTag(TagName.From("dog"), runs.Latest!.Id),
                new MetadataEdit.AcceptRunTag(TagName.From("sea"), runs.Previous!.Id),
            ],
            Assert.Single(runs.Sent).Edits);
    }

    [Fact]
    public async Task UndecidedRows_AreNotSent_AndKeepTheirChoiceOpen()
    {
        var runs = new Runs();
        runs.Apply([Text(DescriptiveField.Title, "Beach"), Text(DescriptiveField.Description, "Sea")]);
        runs.Apply([Text(DescriptiveField.Title, "Beach day"), Text(DescriptiveField.Description, "Sea view")]);
        var model = await runs.OpenAsync();

        model.ChangedRows.Single(row => row.Label == "Title").Choose(FieldResolution.AcceptNew);
        await model.ApplyCommand.ExecuteAsync(null);

        Assert.Equal([new MetadataEdit.AcceptRunValue(DescriptiveField.Title, runs.Latest!.Id)], Assert.Single(runs.Sent).Edits);
        var description = model.ChangedRows.Single(row => row.Label == "Description");
        Assert.True(description.IsDecidable);
        Assert.Null(description.Choice);
    }

    [Fact]
    public async Task AcceptAllNew_AndKeepAllCurrent_FillOnlyTheOptionsARowOffers()
    {
        var runs = EditedTitle();
        runs.Apply([Text(DescriptiveField.Title, "Beach day"), Text(DescriptiveField.Description, "Sea view")], ["dog"]);
        var model = await runs.OpenAsync();
        var title = model.ChangedRows.Single(row => row.Label == "Title");
        var description = model.ChangedRows.Single(row => row.Label == "Description");
        var dog = model.ChangedRows.SelectMany(row => row.DecidableChips).Single();

        model.KeepAllCurrentCommand.Execute(null);

        Assert.Equal(FieldResolution.KeepCurrent, title.Choice);
        Assert.Null(description.Choice);
        Assert.False(dog.Decision);
        Assert.Equal(2, model.DecidedCount);

        model.AcceptAllNewCommand.Execute(null);

        Assert.Equal(FieldResolution.AcceptNew, title.Choice);
        Assert.Equal(FieldResolution.AcceptNew, description.Choice);
        Assert.True(dog.Decision);
        Assert.Empty(runs.Sent);
    }

    [Fact]
    public async Task ApplyButton_CountsTheChoices_AndIsDisabledWithoutAny()
    {
        var runs = new Runs();
        runs.Apply([Text(DescriptiveField.Title, "Beach"), Text(DescriptiveField.Description, "Sea")], ["sea"]);
        runs.Apply([Text(DescriptiveField.Title, "Beach day"), Text(DescriptiveField.Description, "Sea view")], ["dog"]);
        var model = await runs.OpenAsync();

        Assert.Equal("Apply choices", model.ApplyText);
        Assert.False(model.ApplyCommand.CanExecute(null));

        model.ChangedRows[0].Choose(FieldResolution.AcceptNew);
        Assert.Equal("Apply 1 choice", model.ApplyText);
        Assert.True(model.ApplyCommand.CanExecute(null));

        model.AcceptAllNewCommand.Execute(null);
        Assert.Equal("Apply 4 choices", model.ApplyText);

        model.ChangedRows[0].Options[0].IsChecked = false;
        Assert.Equal("Apply 3 choices", model.ApplyText);
    }

    [Fact]
    public async Task Apply_ReloadsTheComparison_AndClosesWhenNothingIsLeftToDecide()
    {
        var runs = new Runs();
        runs.Apply([Text(DescriptiveField.Title, "Beach"), Text(DescriptiveField.Description, "Sea")], ["sea"]);
        runs.Apply([Text(DescriptiveField.Title, "Beach day"), Text(DescriptiveField.Description, "Sea view")], ["dog"]);
        var closed = 0;
        var model = await runs.OpenAsync(() => closed++);

        model.ChangedRows.Single(row => row.Label == "Title").Choose(FieldResolution.AcceptNew);
        await model.ApplyCommand.ExecuteAsync(null);

        // The resolved row stays listed (its runs still differ) with the accepted value and nothing to decide.
        var title = model.ChangedRows.Single(row => row.Label == "Title");
        Assert.False(title.IsDecidable);
        Assert.True(title.IsAccepted);
        Assert.Equal("Beach day", title.User.Text);
        Assert.Equal(0, model.DecidedCount);
        Assert.True(model.HasDecidable);
        Assert.Equal(0, closed);

        model.AcceptAllNewCommand.Execute(null);
        model.ChangedRows.SelectMany(row => row.DecidableChips).Single(chip => chip.Text == "−sea").Decision = true;
        await model.ApplyCommand.ExecuteAsync(null);

        Assert.False(model.HasDecidable);
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task StagedRun_ShowsTheInfoBar_CurrentAndStagedColumns_AndApproveOrKeepCurrent()
    {
        var runs = new Runs();
        runs.Apply([Text(DescriptiveField.Title, "Beach"), Text(DescriptiveField.Description, "Sea")]);
        runs.Metadata.EditValue(DescriptiveField.Description, FieldValue.FromText("My sea"), runs.Tick());
        runs.Stage([Text(DescriptiveField.Title, "Beach day"), Text(DescriptiveField.Description, "Sea view")]);

        var model = await runs.OpenAsync();

        Assert.True(model.IsStaged);
        Assert.Equal("Current", model.PreviousColumnText);
        Assert.StartsWith("Staged (llava · ", model.NewColumnText, StringComparison.Ordinal);
        Assert.Equal("Approve all", model.AcceptAllText);
        var rows = model.ChangedRows.ToDictionary(row => row.Label);

        // Untouched and user-owned rows both need a decision; there is no Restore previous.
        Assert.Equal([FieldResolution.AcceptNew, FieldResolution.KeepCurrent], rows["Title"].Options.Select(option => option.Resolution));
        Assert.Equal(["Approve", "Keep current"], rows["Title"].Options.Select(option => option.Label));
        Assert.Equal("Approve for Title", rows["Title"].Options[0].AccessibleName);
        Assert.Equal([FieldResolution.AcceptNew, FieldResolution.KeepCurrent], rows["Description"].Options.Select(option => option.Resolution));
        Assert.Equal("Your value stays unless you choose Approve.", rows["Description"].KeepNote);
        Assert.Equal("Current", rows["Title"].PreviousHeader);
    }

    [Fact]
    public async Task StagedRun_ApplyWaitsUntilEveryRowIsDecided_ThenSendsOneResolution_AndCloses()
    {
        var runs = new Runs();
        runs.Apply([Text(DescriptiveField.Title, "Beach"), Text(DescriptiveField.Description, "Sea")], ["sea"]);
        var staged = runs.Stage([Text(DescriptiveField.Title, "Beach day"), Text(DescriptiveField.Description, "Sea view")], ["dog"]);
        var closed = 0;
        var model = await runs.OpenAsync(() => closed++);
        var rows = model.ChangedRows.ToDictionary(row => row.Label);

        rows["Title"].Choose(FieldResolution.AcceptNew);
        Assert.True(model.IsStagedIncomplete);
        Assert.False(model.ApplyCommand.CanExecute(null));
        Assert.False(await model.ApplyChoicesAsync());
        Assert.Empty(runs.Sent);

        rows["Description"].Choose(FieldResolution.KeepCurrent);
        foreach (var chip in model.ChangedRows.SelectMany(row => row.DecidableChips))
        {
            chip.Decision = chip.Text == "+dog";
        }

        Assert.False(model.IsStagedIncomplete);
        Assert.True(model.ApplyCommand.CanExecute(null));
        await model.ApplyCommand.ExecuteAsync(null);

        var resolve = Assert.IsType<MetadataEdit.ResolveStagedRun>(Assert.Single(Assert.Single(runs.Sent).Edits));
        Assert.Equal(staged.Id, resolve.RunId);
        Assert.Equal(3, resolve.RetainedPreviousRuns);
        Assert.Equal([DescriptiveField.Title], resolve.Decision.ApprovedFields);
        Assert.Equal([DescriptiveField.Description], resolve.Decision.KeptFields);
        Assert.False(runs.Metadata.HasStagedRun);
        Assert.Equal("Beach day", runs.Metadata.GetEffectiveValue(DescriptiveField.Title)?.Value.Text);
        Assert.Equal("Sea", runs.Metadata.GetEffectiveValue(DescriptiveField.Description)?.Value.Text);
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task StagedRun_KeepAllCurrent_DiscardsTheStagedRun_AndChangesNothing()
    {
        var runs = new Runs();
        runs.Apply([Text(DescriptiveField.Title, "Beach")]);
        runs.Stage([Text(DescriptiveField.Title, "Beach day")]);
        var model = await runs.OpenAsync();

        model.KeepAllCurrentCommand.Execute(null);
        await model.ApplyCommand.ExecuteAsync(null);

        Assert.False(runs.Metadata.HasStagedRun);
        Assert.Equal("Beach", runs.Metadata.GetEffectiveValue(DescriptiveField.Title)?.Value.Text);
    }

    [Fact]
    public async Task Apply_ShowsTheServicesError_AndKeepsTheChoices()
    {
        var runs = EditedTitle();
        runs.Error = new MetadataValidationError(MetadataValidationCode.TooManyTags, Limit: 50);
        var model = await runs.OpenAsync();
        var row = Assert.Single(model.ChangedRows);

        row.Choose(FieldResolution.AcceptNew);
        await model.ApplyCommand.ExecuteAsync(null);

        Assert.NotNull(model.ApplyError);
        Assert.Contains("50", model.ApplyError, StringComparison.Ordinal);
        Assert.Equal(FieldResolution.AcceptNew, row.Choice);
        Assert.Equal(1, model.DecidedCount);
    }

    [Theory]
    [InlineData(UnsavedChangesChoice.Save, 1, 1)]
    [InlineData(UnsavedChangesChoice.Discard, 1, 0)]
    [InlineData(UnsavedChangesChoice.Stay, 0, 0)]
    public async Task Close_WithChoicesNotApplied_AsksSaveDiscardOrStay(UnsavedChangesChoice answer, int expectedClosed, int expectedSent)
    {
        var runs = EditedTitle();
        var asked = new List<string>();
        runs.Guard.Ask = prompt =>
        {
            asked.Add(prompt.Message);
            return Task.FromResult(answer);
        };
        var closed = 0;
        var model = await runs.OpenAsync(() => closed++);
        Assert.Single(model.ChangedRows).Choose(FieldResolution.AcceptNew);

        await model.CloseCommand.ExecuteAsync(null);

        Assert.Single(asked);
        Assert.Equal(expectedClosed, closed);
        Assert.Equal(expectedSent, runs.Sent.Count);
        Assert.Equal(answer == UnsavedChangesChoice.Stay, model.HasPendingChoices);
    }

    [Fact]
    public async Task Close_WithoutChoices_DoesNotAsk_AndTheGuardKnowsAboutPendingChoices()
    {
        var runs = EditedTitle();
        runs.Guard.Ask = _ => throw new InvalidOperationException("No prompt expected.");
        var closed = 0;
        var model = await runs.OpenAsync(() => closed++);

        Assert.False(runs.Guard.HasUnsavedChanges);
        await model.CloseCommand.ExecuteAsync(null);
        Assert.Equal(1, closed);

        model.ChangedRows[0].Choose(FieldResolution.KeepCurrent);
        Assert.True(runs.Guard.HasUnsavedChanges);
        model.Dispose();
        Assert.False(runs.Guard.HasUnsavedChanges);
    }

    [Fact]
    public Task Keys_123PickTheFocusedRowsResolution_AndShiftAKFillEveryRow() => TestApp.RunAsync(() =>
    {
        var runs = EditedTitle();
        runs.Apply([Text(DescriptiveField.Title, "Beach day"), Text(DescriptiveField.Description, "Sea view")]);
        var model = new RunComparisonViewModel(runs, TestLocalizer.EnUs());
        var opening = model.OpenAsync(runs.ItemId, () => { });
        Pump.Until(() => opening.IsCompleted);
        var view = new ComparisonView { DataContext = model };
        var window = new Window { Content = view, Width = 1400, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var rows = view.GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("Row") && border.DataContext is ComparisonRowViewModel { IsDecidable: true }).ToList();
        var title = (ComparisonRowViewModel)rows[0].DataContext!;
        var description = (ComparisonRowViewModel)rows[1].DataContext!;

        Press(rows[0], Key.D3, PhysicalKey.Digit3);
        Assert.Equal(FieldResolution.RestorePrevious, title.Choice);
        Press(rows[0], Key.D2, PhysicalKey.Digit2);
        Assert.Equal(FieldResolution.KeepCurrent, title.Choice);

        // Keep current isn't offered on a field without a user value: 2 is ignored there.
        Press(rows[1], Key.D2, PhysicalKey.Digit2);
        Assert.Null(description.Choice);
        Press(rows[1], Key.D1, PhysicalKey.Digit1);
        Assert.Equal(FieldResolution.AcceptNew, description.Choice);

        Press(rows[0], Key.K, PhysicalKey.K, KeyModifiers.Shift);
        Assert.Equal(FieldResolution.KeepCurrent, title.Choice);
        Press(rows[0], Key.A, PhysicalKey.A, KeyModifiers.Shift);
        Assert.Equal(FieldResolution.AcceptNew, title.Choice);
        window.Close();

        static void Press(Control target, Key key, PhysicalKey physical, KeyModifiers modifiers = KeyModifiers.None) =>
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, PhysicalKey = physical, KeyModifiers = modifiers, Source = target });
    });

    [Theory]
    [InlineData(PhysicalKey.Digit1, KeyModifiers.None)]
    [InlineData(PhysicalKey.NumPad3, KeyModifiers.None)]
    [InlineData(PhysicalKey.S, KeyModifiers.None)]
    [InlineData(PhysicalKey.A, KeyModifiers.Shift)]
    [InlineData(PhysicalKey.K, KeyModifiers.Shift)]
    public Task Keys_OfTheComparison_AreNotTakenByAGeneralShortcut(PhysicalKey key, KeyModifiers modifiers) => TestApp.RunAsync(async () =>
    {
        var model = await EditedTitle().OpenAsync();
        var view = new Ui.Views.Review.RunComparisonView { DataContext = model };
        var window = new Window { Width = 900, Height = 700, Content = view };
        var ran = KeyProbe.Attach(window, KeyProbe.Chord(key, modifiers), KeyProbe.Chord(PhysicalKey.Q));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled).Focus());

        window.KeyPressQwerty(key, (RawInputModifiers)modifiers);
        window.KeyPressQwerty(PhysicalKey.Q, RawInputModifiers.None);

        Assert.Equal([KeyProbe.Chord(PhysicalKey.Q)], ran);
        window.Close();
    });

    private static (DescriptiveField Field, FieldValue Value) Text(DescriptiveField field, string text) => (field, FieldValue.FromText(text));

    // A title the user edited after the first run, with a new suggestion from the second: it offers all three options.
    private static Runs EditedTitle()
    {
        var runs = new Runs();
        runs.Apply([Text(DescriptiveField.Title, "Beach"), Text(DescriptiveField.Description, "Sea")]);
        runs.Metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Sunny day"), runs.Tick());
        runs.Apply([Text(DescriptiveField.Title, "Beach day"), Text(DescriptiveField.Description, "Sea")]);
        return runs;
    }

    /// <summary>
    /// Applies describer (or other) runs to one item's metadata, and answers the comparison and details queries.
    /// </summary>
    private sealed class Runs : FakeSender
    {
        private readonly ModelRegistration model = ModelRegistration.Create("onnx", "llava", "1.6", null, null, DateTimeOffset.UnixEpoch);
        private DateTimeOffset now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

        public Runs() => Metadata = new ItemMetadata(ItemId);

        public Id<MediaItem> ItemId { get; } = Id<MediaItem>.New();

        public ItemMetadata Metadata { get; }

        public AnalysisRun? Previous { get; private set; }

        public AnalysisRun? Latest { get; private set; }

        public List<EditMetadataCommand> Sent { get; } = [];

        public MetadataValidationError? Error { get; set; }

        public UnsavedChangesGuard Guard { get; } = new(TestLocalizer.EnUs());

        public DateTimeOffset Tick() => now = now.AddDays(1);

        public void Apply(IEnumerable<(DescriptiveField Field, FieldValue Value)> values, string[]? tags = null, string analyzer = AnalyzerKeys.Describer, int retained = 1)
        {
            var at = Tick();
            var run = AnalysisRun.Start(ItemId, analyzer, model, "v1", at);
            run.Complete(at);
            if (analyzer == AnalyzerKeys.Describer)
            {
                Previous = Metadata.GetActiveRun(analyzer);
                Latest = run;
            }

            Metadata.ApplyRun(
                run,
                values.Select(value => AiFieldValue.For(run, value.Field, value.Value, null, at)),
                (tags ?? []).Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.8, at)),
                retained);
        }

        public AnalysisRun Stage(IEnumerable<(DescriptiveField Field, FieldValue Value)> values, string[]? tags = null)
        {
            var at = Tick();
            var run = AnalysisRun.Start(ItemId, AnalyzerKeys.Describer, model, "v1", at);
            run.Complete(at);
            Metadata.StageRun(
                run,
                values.Select(value => AiFieldValue.For(run, value.Field, value.Value, null, at)),
                (tags ?? []).Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.8, at)));
            return run;
        }

        public async Task<RunComparisonViewModel> OpenAsync(Action? close = null)
        {
            var comparison = new RunComparisonViewModel(this, TestLocalizer.EnUs(), guard: Guard);
            await comparison.OpenAsync(ItemId, close ?? (() => { }));
            return comparison;
        }

        protected override object? Handle(object request) => request switch
        {
            GetRunComparisonQuery => Metadata.CompareRuns() is { } comparison
                ? new RunComparisonView(ItemId, comparison, new Dictionary<Id<ModelRegistration>, string> { [model.Id] = "llava" }, RetainedPreviousRuns: 3)
                : null,
            GetItemDetailsQuery => null,
            EditMetadataCommand command => Edit(command),
            _ => base.Handle(request),
        };

        // Writes the comparison's edits as the service does, so the reload shows what they resolved.
        private EditMetadataResult Edit(EditMetadataCommand command)
        {
            Sent.Add(command);
            if (Error is { } error)
            {
                return new EditMetadataResult([], error);
            }

            var at = Tick();
            foreach (var edit in command.Edits)
            {
                switch (edit)
                {
                    case MetadataEdit.AcceptRunValue value:
                        Metadata.AcceptRunValue(value.Field, value.RunId, at);
                        break;
                    case MetadataEdit.AcceptRunTag tag:
                        Metadata.AcceptRunTag(tag.Tag, tag.RunId, at);
                        break;
                    case MetadataEdit.DismissFieldSuggestion dismiss:
                        Metadata.DismissSuggestion(dismiss.Field);
                        break;
                    case MetadataEdit.RejectTag reject:
                        Metadata.RejectTag(reject.Tag, at);
                        break;
                    case MetadataEdit.SettleRemovedTag settle:
                        Metadata.RejectTag(settle.Tag, at);
                        break;
                    case MetadataEdit.ResolveStagedRun resolve:
                        Metadata.ResolveStagedRun(resolve.RunId, resolve.Decision, resolve.RetainedPreviousRuns, at);
                        break;
                    default:
                        throw new NotSupportedException(edit.GetType().Name);
                }
            }

            return new EditMetadataResult([ItemId]);
        }
    }
}
