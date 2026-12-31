using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Desktop.Updates;
using MediaFileClassifier.Testing.Updates;

namespace MediaFileClassifier.Desktop.Tests.Updates;

public sealed class UpdateAtStartTests
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public void IsAllowed_OnlyForAnOrdinaryStartWithNoOtherCopy(bool isClick, bool anotherRuns, bool expected)
    {
        string[] args = isClick ? [NotificationIdentity.ClickArgument] : ["--data-dir", "D:\\Other"];

        Assert.Equal(expected, UpdateAtStart.IsAllowed(args, new FakeRunningAppCopies { AnotherRuns = anotherRuns }));
    }
}
