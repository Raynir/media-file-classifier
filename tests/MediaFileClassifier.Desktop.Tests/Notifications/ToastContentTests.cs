using System.Text;
using System.Xml.Linq;
using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;

namespace MediaFileClassifier.Desktop.Tests.Notifications;

/// <summary>
/// Tests for the XML that Windows gets for a notification (E15-S03).
/// </summary>
public sealed class ToastContentTests
{
    private static readonly Guid Entry = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Fact]
    public void FullNotification_HasItsTexts_ButtonsAndClicks()
    {
        var toast = Parse(new SystemNotification("import", "Import finished")
        {
            EntryId = Entry,
            Details = "1,204 imported & 12 <failed>",
            LibraryDirectory = @"D:\Фото \ & more",
            LibraryName = "Family photos",
            IsSilent = true,
            Buttons = ["View failed items", "Show", "A third one"],
        });

        var texts = toast.Descendants("text").ToList();
        Assert.Equal(["Import finished", "1,204 imported & 12 <failed>", "Family photos"], texts.Select(text => text.Value));
        Assert.Equal("attribution", texts[2].Attribute("placement")?.Value);
        Assert.Equal("true", toast.Element("audio")?.Attribute("silent")?.Value);
        Assert.Equal(new NotificationLaunch(Entry, @"D:\Фото \ & more", null, null), Launch(toast.Attribute("launch")));

        var buttons = toast.Descendants("action").ToList();
        Assert.Equal(["View failed items", "Show"], buttons.Select(button => button.Attribute("content")?.Value));
        Assert.Equal([0, 1], buttons.Select(button => Launch(button.Attribute("arguments")).Button));
        Assert.All(buttons, button => Assert.Equal(Entry, Launch(button.Attribute("arguments")).Entry));
    }

    [Fact]
    public void TitleOnly_HasNothingElse_AndSounds()
    {
        var toast = Parse(new SystemNotification("quit", "Still working"));

        Assert.Single(toast.Descendants("text"));
        Assert.Null(toast.Element("actions"));
        Assert.Null(toast.Element("audio"));
    }

    [Fact]
    public void ChosenDataFolder_IsCarried()
    {
        var toast = XElement.Parse(ToastContent.ToXml(new SystemNotification("a", "A"), @"D:\Data"));

        Assert.Equal(@"D:\Data", Launch(toast.Attribute("launch")).Data);
    }

    [Fact]
    public void CharactersThatXmlCannotHold_AreLeftOut_AndPairsStay()
    {
        var toast = Parse(new SystemNotification("a", "a\u0001b\uD800c\uFFFFd 😀"));

        Assert.Equal("abcd 😀", toast.Descendants("text").Single().Value);
    }

    [Theory]
    [InlineData(150, 150)]
    [InlineData(151, 150)]
    public void LongTitle_IsCut(int length, int expected)
    {
        var title = Parse(new SystemNotification("a", new string('x', length))).Descendants("text").Single().Value;

        Assert.Equal(expected, title.Length);
        Assert.Equal(length > expected, title.EndsWith('…'));
    }

    [Fact]
    public void CutTitle_KeepsNoHalfOfAPair() =>
        Assert.Equal(new string('x', 148) + "…", Parse(new SystemNotification("a", new string('x', 148) + "😀😀")).Descendants("text").Single().Value);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LongestTextsAndPaths_StayBelowTheLimitOfWindows(bool hasChosenDataFolder)
    {
        var folder = @"D:\" + new string('Ж', 250);
        var xml = ToastContent.ToXml(
            new SystemNotification("a", new string('Ж', 500))
            {
                EntryId = Entry,
                Details = new string('Ж', 5000),
                LibraryDirectory = folder,
                LibraryName = new string('Ж', 250),
                Buttons = [new string('Ж', 100), new string('Ж', 100)],
            },
            hasChosenDataFolder ? folder : null);

        Assert.InRange(Encoding.UTF8.GetByteCount(xml), 1, 5 * 1024);
    }

    [Fact]
    public void TagsAndGroups_FitWindows_AndFollowTheFolders()
    {
        Assert.InRange(ToastContent.Tag(new string('k', 500)).Length, 1, 64);
        Assert.NotEqual(ToastContent.Tag("a"), ToastContent.Tag("b"));
        Assert.Equal(ToastContent.Group(@"D:\data", @"D:\Lib"), ToastContent.Group(@"D:\DATA\", @"d:\lib\"));
        Assert.NotEqual(ToastContent.Group(@"D:\data", @"D:\Lib"), ToastContent.Group(@"D:\data", null));
        Assert.NotEqual(ToastContent.Group(@"D:\data", null), ToastContent.Group(@"D:\other", null));
    }

    private static XElement Parse(SystemNotification notification) => XElement.Parse(ToastContent.ToXml(notification, chosenDataDirectory: null));

    private static NotificationLaunch Launch(XAttribute? text) => NotificationLaunch.Parse(text?.Value);
}
