namespace MediaFileClassifier.InstallLauncher.Tests;

public sealed class InstallFolderRulesTests
{
    private static readonly IReadOnlyList<string> Protected =
    [
        @"C:\Windows",
        @"C:\Program Files",
        @"C:\Program Files (x86)",
        @"C:\ProgramData",
    ];

    private static InstallFolderRules.Result Validate(string? input, params string[]? entries) =>
        InstallFolderRules.Validate(input, Protected, _ => entries);

    [Theory]
    [InlineData(@"D:\Apps\MediaFileClassifier")]
    [InlineData(@"D:\Apps\MediaFileClassifier\")]
    [InlineData("  \"D:\\Apps\\MediaFileClassifier\"  ")]
    [InlineData(@"D:\Apps\Sub\..\MediaFileClassifier")]
    public void A_new_folder_is_accepted_and_normalised(string input)
    {
        var result = Validate(input, entries: null!);

        Assert.True(result.IsValid);
        Assert.Equal(@"D:\Apps\MediaFileClassifier", result.Folder, ignoreCase: true);
    }

    [Fact]
    public void A_folder_whose_name_only_starts_like_a_protected_one_is_accepted()
    {
        var result = Validate(@"C:\Program Files Extra\App", entries: null!);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void An_empty_existing_folder_is_accepted()
    {
        Assert.True(Validate(@"D:\Apps\Mine", entries: []).IsValid);
    }

    [Fact]
    public void An_earlier_install_of_the_app_is_accepted()
    {
        var result = Validate(@"D:\Apps\MediaFileClassifier", "Update.exe", "current", "packages", "Media File Classifier.exe");

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("current")]
    [InlineData("Update.exe")]
    public void Half_an_install_does_not_count_as_an_earlier_install(string only)
    {
        Assert.False(Validate(@"D:\Apps\Other", only, "photos").IsValid);
    }

    [Fact]
    public void An_install_of_another_velopack_app_is_refused()
    {
        Assert.False(Validate(@"D:\Apps\Other", "Update.exe", "current", "Other App.exe").IsValid);
    }

    [Fact]
    public void A_folder_with_someone_elses_files_is_refused_because_uninstall_deletes_it()
    {
        var result = Validate(@"D:\Photos", "holiday.jpg");

        Assert.False(result.IsValid);
        Assert.Contains("uninstalling deletes", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData("D:")]
    public void A_drive_root_is_refused(string input)
    {
        Assert.False(Validate(input, entries: null!).IsValid);
    }

    [Theory]
    [InlineData(@"C:\Windows")]
    [InlineData(@"c:\windows\system32\app")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files\MediaFileClassifier")]
    [InlineData(@"C:\Program Files (x86)\MediaFileClassifier")]
    [InlineData(@"C:\ProgramData\MediaFileClassifier")]
    [InlineData(@"C:\Windows\..\Windows\Temp\App")]
    public void A_protected_folder_or_anything_under_it_is_refused(string input)
    {
        var result = Validate(input, entries: null!);

        Assert.False(result.IsValid);
        Assert.Contains("administrator", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"relative\folder")]
    [InlineData(@"\\server\share\app")]
    [InlineData("//server/share/app")]
    [InlineData(@"\\?\C:\Apps\MediaFileClassifier")]
    [InlineData(@"D:Apps\MediaFileClassifier")]
    [InlineData("D:\\Apps\\Media|Classifier")]
    [InlineData("D:\\Apps\\Media?Classifier")]
    public void A_path_that_isnt_a_full_local_path_is_refused(string? input)
    {
        Assert.False(Validate(input, entries: null!).IsValid);
    }

    [Fact]
    public void A_very_long_path_is_refused()
    {
        var input = @"D:\" + new string('a', 150) + @"\" + new string('b', 100);

        Assert.False(Validate(input, entries: null!).IsValid);
    }

    [Fact]
    public void Browse_adds_the_apps_own_subfolder()
    {
        Assert.Equal(@"D:\Apps\MediaFileClassifier", InstallFolderRules.FromBrowse(@"D:\Apps\"));
        Assert.Equal(@"D:\MediaFileClassifier", InstallFolderRules.FromBrowse(@"D:\"));
    }

    [Fact]
    public void Protected_folders_come_from_the_environment_without_blanks_or_duplicates()
    {
        var env = new Dictionary<string, string?>
        {
            ["WINDIR"] = @"C:\Windows\",
            ["ProgramFiles"] = @"C:\Program Files",
            ["ProgramW6432"] = @"C:\Program Files",
            ["ProgramFiles(x86)"] = "",
        };

        var folders = InstallFolderRules.ProtectedFolders(name => env.GetValueOrDefault(name));

        Assert.Equal([@"C:\Windows", @"C:\Program Files"], folders);
    }

    [Fact]
    public void Setup_arguments_quote_the_folder_and_pass_the_extra_arguments_on()
    {
        var arguments = InstallFolderRules.BuildSetupArguments(@"D:\My Apps\MediaFileClassifier", ["--silent"]);

        Assert.Equal("--installto \"D:\\My Apps\\MediaFileClassifier\" --silent", arguments);
    }

    [Fact]
    public void Setup_arguments_leave_a_plain_path_unquoted_and_escape_embedded_quotes()
    {
        Assert.Equal(@"--installto D:\Apps\MediaFileClassifier", InstallFolderRules.BuildSetupArguments(@"D:\Apps\MediaFileClassifier", []));
        Assert.Equal("--installto D:\\a \"x \\\"y\\\"\"", InstallFolderRules.BuildSetupArguments(@"D:\a", ["x \"y\""]));
    }
}
