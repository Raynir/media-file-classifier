using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Ui.ViewModels.Collections;

namespace MediaFileClassifier.Ui.Tests.Collections;

public sealed class CollectionNameViewModelTests
{
    private static CollectionNameViewModel Create(
        string initial = "",
        string[]? siblings = null,
        Func<string, Task<CollectionNameError?>>? save = null,
        bool rename = false) =>
        new(rename, initial, siblings ?? ["Wedding", "Wallpapers"], save ?? (_ => Task.FromResult<CollectionNameError?>(null)), TestLocalizer.EnUs(), TimeSpan.Zero);

    [Fact]
    public void Create_StartsEmptyAndDisabled_WithoutAnError()
    {
        var name = Create();

        Assert.False(name.IsValid);
        Assert.False(name.HasError);
        Assert.False(name.ConfirmCommand.CanExecute(null));
        Assert.Equal("New collection", name.Title);
        Assert.Equal("Create", name.ConfirmLabel);
    }

    [Theory]
    [InlineData("Ryan Gosling")]
    [InlineData("  Holiday  ")]
    public void Name_FollowingTheRule_EnablesThePrimaryButton(string text)
    {
        var name = Create();

        name.Name = text;

        Assert.True(name.IsValid);
        Assert.False(name.HasError);
        Assert.True(name.ConfirmCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("wedding")]
    [InlineData("  WEDDING ")]
    public void Name_TakenByASibling_IgnoringCaseAndSpaces_ShowsTheErrorAndDisablesTheButton(string text)
    {
        var name = Create();

        name.Name = text;

        Assert.False(name.IsValid);
        Assert.Equal("A collection named \"WEDDING\" already exists here.".Replace("WEDDING", text.Trim()), name.Error);
        Assert.False(name.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public void Name_Blank_AfterTyping_ShowsTheErrorUnderTheField()
    {
        var name = Create();

        name.Name = "a";
        name.Name = "   ";

        Assert.False(name.IsValid);
        Assert.Equal("Name can't be empty.", name.Error);
    }

    [Fact]
    public void Name_Of100Characters_IsAccepted_AndOf101IsTooLong()
    {
        var name = Create();

        name.Name = new string('x', 100);
        Assert.True(name.IsValid);

        name.Name = new string('x', 101);
        Assert.False(name.IsValid);
        Assert.Equal("Names can be up to 100 characters.", name.Error);
    }

    [Fact]
    public void Rename_ToTheSameNameWithOtherCase_IsAllowed_WhenTheCollectionItselfIsNotASibling()
    {
        var name = Create("Wedding", siblings: ["Wallpapers"], rename: true);

        name.Name = "WEDDING";

        Assert.True(name.IsValid);
        Assert.Equal("Rename collection", name.Title);
        Assert.Equal("Rename", name.ConfirmLabel);
        Assert.True(name.IsRename);
    }

    [Fact]
    public async Task Confirm_SavesTheTrimmedName_AndAnswersYes()
    {
        string? saved = null;
        var name = Create(save: text =>
        {
            saved = text;
            return Task.FromResult<CollectionNameError?>(null);
        });
        bool? answer = null;
        name.Answered += (_, value) => answer = value;

        name.Name = "  Holiday ";
        await name.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal("  Holiday ", saved);
        Assert.Equal("Holiday", name.SavedName);
        Assert.True(answer);
    }

    [Fact]
    public async Task Confirm_WhenTheNameWasTakenMeanwhile_StaysOpenWithTheError()
    {
        var name = Create(save: _ => Task.FromResult<CollectionNameError?>(CollectionNameError.Taken));
        bool? answer = null;
        name.Answered += (_, value) => answer = value;

        name.Name = "Holiday";
        await name.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(answer);
        Assert.Equal("A collection named \"Holiday\" already exists here.", name.Error);
        Assert.True(name.IsValid);
    }

    [Fact]
    public async Task Confirm_WhenSavingFails_StaysOpenWithAGeneralError()
    {
        var name = Create(save: _ => throw new IOException("disk full"));
        bool? answer = null;
        name.Answered += (_, value) => answer = value;

        name.Name = "Holiday";
        await name.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(answer);
        Assert.Equal("Couldn't save the collection. disk full", name.Error);
        Assert.False(name.IsSaving);
    }

    [Fact]
    public void Cancel_AnswersNo()
    {
        var name = Create();
        bool? answer = null;
        name.Answered += (_, value) => answer = value;

        name.CancelCommand.Execute(null);

        Assert.False(answer);
    }
}
