using MediaFileClassifier.Ui.Controls;

namespace MediaFileClassifier.Ui.Tests.Controls;

/// <summary>
/// How a stacked bar divides its width (<see cref="StackedBar"/>).
/// </summary>
public sealed class StackedBarTests
{
    [Fact]
    public void Parts_ShareTheWidthWithoutTheGaps()
    {
        var parts = StackedBar.Divide(104, [50, 25, 25]);

        Assert.Equal([(0.0, 50.0), (52.0, 25.0), (79.0, 25.0)], parts);
    }

    [Fact]
    public void ATinyPart_StaysVisible_AndTheBarStaysFull()
    {
        var parts = StackedBar.Divide(104, [1_000_000, 1, 1]);

        Assert.Equal(2, parts[1].Width);
        Assert.Equal(2, parts[2].Width);
        Assert.Equal(104, parts[2].Left + parts[2].Width, 6);
    }

    // Giving the tiny part its width takes the next one below the minimum too.
    [Fact]
    public void APartThatFallsBelowTheMinimum_GetsItToo()
    {
        var parts = StackedBar.Divide(34, [1, 67, 932]);

        Assert.All(parts, part => Assert.True(part.Width >= 2));
        Assert.Equal(34, parts[2].Left + parts[2].Width, 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void NoRoom_GivesNoParts(double width) => Assert.Empty(StackedBar.Divide(width, [1, 1, 1]));

    [Fact]
    public void NothingToShow_GivesNoParts()
    {
        Assert.Empty(StackedBar.Divide(100, []));
        Assert.Empty(StackedBar.Divide(100, [0, 0]));
    }
}
