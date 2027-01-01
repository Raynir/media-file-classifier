using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Infrastructure.Tests.Playback;

public sealed class ExternalPlayerTemplateTests
{
    private static readonly TimeSpan Start = TimeSpan.FromSeconds(3725.9);

    [Theory]
    [InlineData(@"D:\Videos\Example clip.mp4")]
    [InlineData(@"D:\Videos\it's ""quoted"" ’and‘ “curly”.mp4")]
    [InlineData(@"D:\Videos\a & b | c ^ d.mp4")]
    [InlineData(@"D:\Videos\100% %PATH% %1.mp4")]
    [InlineData(@"D:\Videos\-rf --start=5.mp4")]
    [InlineData(@"D:\Videos\{time} {seconds} {file}.mp4")]
    [InlineData(@"D:\Videos\$& $1 ends with a backslash\")]
    public void Fill_AnyFileName_IsOneArgumentAsItIs(string path)
    {
        var arguments = ExternalPlayerTemplate.Fill("--start-time={seconds} {file}", path, Start);

        Assert.Equal(["--start-time=3725", path], arguments);
    }

    [Theory]
    [InlineData(VideoPlayerKind.Vlc, "--no-one-instance|--start-time=3725|F")]
    [InlineData(VideoPlayerKind.Mpv, "--start=3725|--|F")]
    [InlineData(VideoPlayerKind.Mpchc, "F|/startpos|01:02:05")]
    public void Fill_Preset_MakesThePlayersArguments(VideoPlayerKind kind, string expected)
    {
        var arguments = ExternalPlayerTemplate.Fill(ExternalPlayerTemplate.Preset(kind)!, "F", Start);

        Assert.Equal(expected.Split('|'), arguments);
    }

    [Theory]
    [InlineData(VideoPlayerKind.Default)]
    [InlineData(VideoPlayerKind.Custom)]
    public void Preset_DefaultAndCustom_HaveNone(VideoPlayerKind kind) => Assert.Null(ExternalPlayerTemplate.Preset(kind));

    [Theory]
    [InlineData("  {file}\t/seek={time}  ", "{file}|/seek={time}")]
    [InlineData("\"--title=My video\" {file}", "--title=My video|{file}")]
    [InlineData("--title=\"My video\" \"\" {file}", "--title=My video||{file}")]
    [InlineData("\"{file}\"", "{file}")]
    public void Split_QuotesKeepTextTogether(string template, string expected)
        => Assert.Equal(expected.Split('|'), ExternalPlayerTemplate.Split(template));

    [Theory]
    [InlineData("{file} \"", ExternalPlayerTemplateProblem.UnbalancedQuotes, null)]
    [InlineData("{file} {frame}", ExternalPlayerTemplateProblem.UnknownPlaceholder, "{frame}")]
    [InlineData("{File}", ExternalPlayerTemplateProblem.UnknownPlaceholder, "{File}")]
    [InlineData("--start={seconds}", ExternalPlayerTemplateProblem.MissingFile, null)]
    [InlineData("", ExternalPlayerTemplateProblem.MissingFile, null)]
    public void Check_BadTemplate_SaysWhatIsWrong(string template, ExternalPlayerTemplateProblem problem, string? placeholder)
    {
        var check = ExternalPlayerTemplate.Check(template);

        Assert.Equal((problem, placeholder), (check.Problem, check.Placeholder));
        Assert.Throws<ArgumentException>(() => ExternalPlayerTemplate.Fill(template, "F", Start));
    }

    [Theory]
    [InlineData("{file}", false)]
    [InlineData("{file} {seconds}", true)]
    [InlineData("{file} /t={time}", true)]
    public void Check_GoodTemplate_SaysWhetherItPassesTheTime(string template, bool hasTime)
    {
        var check = ExternalPlayerTemplate.Check(template);

        Assert.Equal((ExternalPlayerTemplateProblem.None, hasTime), (check.Problem, check.HasTime));
    }

    [Fact]
    public void Fill_NegativeTime_StartsAtTheStart()
        => Assert.Equal(["0", "00:00:00", "F"], ExternalPlayerTemplate.Fill("{seconds} {time} {file}", "F", TimeSpan.FromSeconds(-2)));
}
