using MediaFileClassifier.Desktop.Platform;

namespace MediaFileClassifier.Desktop.Tests.Platform;

// E14-S09-T03 (MFC-502): Windows' "Animation effects".
public sealed class WindowsAnimationSettingsTests
{
    private const uint SettingChange = 0x001A;

    [Fact]
    public void AreAnimationsEnabled_IsReadEveryTime()
    {
        var enabled = true;
        var settings = new WindowsAnimationSettings(() => enabled);

        enabled = false;

        Assert.False(settings.AreAnimationsEnabled);
    }

    [Theory]
    [InlineData(SettingChange, true, 1)]
    [InlineData(SettingChange, false, 0)]
    [InlineData(0x0218u, true, 0)]
    public void Changed_IsRaised_OnlyWhenASettingChangeChangedTheValue(uint message, bool flips, int expected)
    {
        var enabled = true;
        var settings = new WindowsAnimationSettings(() => enabled);
        var changes = 0;
        settings.Changed += (_, _) => changes++;
        enabled = !flips;
        var handled = false;

        settings.OnWindowMessage(0, message, 0, 0, ref handled);
        settings.OnWindowMessage(0, message, 0, 0, ref handled);

        Assert.Equal(expected, changes);
        Assert.False(handled);
    }

    [Fact]
    public void TheRealSetting_CanBeRead() => Assert.Null(Record.Exception(() => new WindowsAnimationSettings().AreAnimationsEnabled));
}
