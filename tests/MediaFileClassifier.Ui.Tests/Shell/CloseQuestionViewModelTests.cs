using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// Tests for the texts and answers of <see cref="CloseQuestionViewModel"/> (E05-S07-T02).
/// </summary>
public sealed class CloseQuestionViewModelTests
{
    private const string ItemsContinue = "Quit: the items continue the next time you open this library.";

    public static TheoryData<CloseState, string[], string> Texts => new()
    {
        { new CloseState(1488), ["1,488 items are still processing."], ItemsContinue },
        { new CloseState(1), ["1 item is still processing."], ItemsContinue },
        { new CloseState(1488, IsPaused: true), ["1,488 items are paused."], ItemsContinue },
        { new CloseState(1, IsPaused: true), ["1 item is paused."], ItemsContinue },
        { new CloseState(IsBackupRunning: true), ["A backup is running."], "Quit: the backup is cancelled." },
        {
            new CloseState(3, IsBackupRunning: true),
            ["A backup is running.", "3 items are still processing."],
            "Quit: the backup is cancelled. The items continue the next time you open this library."
        },
        { new CloseState(IsRestoreRunning: true), ["A restore is running."], "Quit: the app closes when it's done." },
        { new CloseState(IsUndoRunning: true), ["An undo is running."], "Quit: the app closes when it's done." },
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public void Message_SaysWhatIsGoingOn(CloseState state, string[] lines, string quitHelp)
    {
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        var question = new CloseQuestionViewModel(state, TestLocalizer.EnUs());

        Assert.Equal(lines, question.Message.Split(Environment.NewLine));
        Assert.Equal(quitHelp, question.QuitHelp);
    }

    [Fact]
    public void Commands_Answer()
    {
        var question = new CloseQuestionViewModel(new CloseState(1), TestLocalizer.EnUs());
        var answers = new List<CloseAnswer>();
        question.Answered += (_, answer) => answers.Add(answer);

        question.KeepRunningCommand.Execute(null);
        question.QuitCommand.Execute(null);
        question.CancelCommand.Execute(null);

        Assert.Equal([CloseAnswer.KeepRunning, CloseAnswer.Quit, CloseAnswer.Cancel], answers);
    }
}
