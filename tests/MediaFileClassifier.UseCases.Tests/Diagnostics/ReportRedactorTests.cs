using MediaFileClassifier.UseCases.Diagnostics;

namespace MediaFileClassifier.UseCases.Tests.Diagnostics;

/// <summary>
/// Tests for removing paths and names from report lines (E19-S08-T02, D853), over the shapes the log has: analyzer
/// lines with item paths, exception messages, search text, collection and tag names.
/// </summary>
public sealed class ReportRedactorTests
{
    private const string Prefix = "2026-12-11 14:07:55.123 +01:00 [INF] MediaFileClassifier.Desktop.Program: ";

    private static readonly RedactionContext Context = new()
    {
        UserProfile = @"C:\Users\Ann",
        AppDataDirectory = @"C:\Users\Ann\AppData\Local\MediaFileClassifier",
        ProgramDirectories = [@"C:\Users\Ann\AppData\Local\MediaFileClassifier.App\current", @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1"],
        LibraryDirectories = [@"D:\Media\Family.mfc", @"E:\Old\Archive.mfc"],
        Names = ["Family", "Holidays Italy", "Grandma", "Program", "2024", "x"],
        SearchTexts = ["red car at the beach"],
        UserName = "Ann",
        MachineName = "ANN-LAPTOP",
    };

    [Theory]
    [InlineData(@"Analysing ""D:\Holidays\Italy\IMG_0042.jpg"" with SigLIP 2 on GPU", @"Analysing ""D:\<folder 1>\<folder 2>\<file 1>.jpg"" with SigLIP 2 on GPU")]
    [InlineData(@"Import stage ""Hash"" failed for ""\\nas\photos\Trip\a b.heic""", @"Import stage ""Hash"" failed for ""\\<folder 1>\<folder 2>\<folder 3>\<file 1>.heic""")]
    [InlineData(@"Watching ""C:\Users\Ann\Pictures\Trip to Rome""", @"Watching ""%USERPROFILE%\Pictures\<folder 1>""")]
    [InlineData(@"Opened library ""D:\Media\Family.mfc""", @"Opened library ""<library>""")]
    [InlineData(@"Backed up library ""E:\Old\Archive.mfc"" to ""E:\Old\Archive.mfc\backups\library-1.db""", @"Backed up library ""<library 2>"" to ""<library 2>\backups\<file 1>.db""")]
    [InlineData(@"Deleted ""D:\Media\Family.mfc\thumbnails\ab\cd.webp""", @"Deleted ""<library>\thumbnails\<folder 1>\<file 1>.webp""")]
    [InlineData(@"Loading ""C:\Users\Ann\AppData\Local\MediaFileClassifier\models\siglip2\model.onnx""", @"Loading ""<app data>\models\siglip2\model.onnx""")]
    [InlineData(@"   at Loader.Load() in C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1\System.Private.CoreLib.dll", @"   at Loader.Load() in C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1\System.Private.CoreLib.dll")]
    [InlineData(@"Started ""C:\Users\Ann\AppData\Local\MediaFileClassifier.App\current\MediaFileClassifier.exe""", @"Started ""%USERPROFILE%\AppData\Local\MediaFileClassifier.App\current\MediaFileClassifier.exe""")]
    [InlineData(@"System.IO.FileNotFoundException: Could not find file 'E:\Photos\Ann\x.jpg'.", @"System.IO.FileNotFoundException: Could not find file 'E:\<folder 1>\<folder 2>\<file 1>.jpg'.")]
    [InlineData(@"System.UnauthorizedAccessException: Access to the path 'F:\Private Stuff' is denied.", @"System.UnauthorizedAccessException: Access to the path 'F:\<folder 1>' is denied.")]
    [InlineData(@"Could not open E:\My Photos\IMG 1.jpg because it is locked", @"Could not open E:\<folder 1>\<file 1>.jpg because it is locked")]
    [InlineData(@"Can't watch E:\My Photos", @"Can't watch E:\<folder 1>")]
    [InlineData(@"Folder G:\Photos\Kids: access denied", @"Folder G:\<folder 1>\<folder 2>: access denied")]
    [InlineData(@"Moved ""Photos\Italy\a.jpg"" aside", @"Moved ""<path 1>"" aside")]
    [InlineData(@"Couldn't decode ""IMG_0042.jpg"" for the preview", @"Couldn't decode ""<file 1>.jpg"" for the preview")]
    [InlineData(@"Download of ""model.onnx"" failed, try 1 of 3 again in 2 s", @"Download of ""model.onnx"" failed, try 1 of 3 again in 2 s")]
    [InlineData(@"Using ""1.6.0"" of ""http://localhost:1234/v1""", @"Using ""1.6.0"" of ""http://localhost:1234/v1""")]
    [InlineData(@"starting on ""Microsoft Windows 10.0.26300"" (""X64""), "".NET 10.0.16""", @"starting on ""Microsoft Windows 10.0.26300"" (""X64""), "".NET 10.0.16""")]
    [InlineData(@"Setting ""appearance.theme"" changed", @"Setting ""appearance.theme"" changed")]
    [InlineData(@"Native dependency ""FFmpeg"": version ""7.1.1-full_build-www.gyan.dev""", @"Native dependency ""FFmpeg"": version ""7.1.1-full_build-www.gyan.dev""")]
    [InlineData(@"Couldn't read ""holiday.HEIC""", @"Couldn't read ""<file 1>.HEIC""")]
    [InlineData(@"Couldn't read ""holiday.hif""", @"Couldn't read ""<file 1>.hif""")]
    [InlineData(@"   at MediaFileClassifier.Ui.App.Run() in /_/src/MediaFileClassifier.Ui/App.axaml.cs:line 42", @"   at MediaFileClassifier.Ui.App.Run() in /_/src/MediaFileClassifier.Ui/App.axaml.cs:line 42")]
    [InlineData(@"Scanning ""/storage/emulated/0/DCIM/Camera/IMG_1.jpg""", @"Scanning ""/<folder 1>/<folder 2>/<folder 3>/<folder 4>/<folder 5>/<file 1>.jpg""")]
    [InlineData(@"Running analyzer ""describer"" on ""Italy/2024/IMG 1.jpg""", @"Running analyzer ""describer"" on ""<path 1>""")]
    [InlineData(@"Import stage ""Hash"" failed for ""Kids/a.png""", @"Import stage ""Hash"" failed for ""<path 1>""")]
    [InlineData(@"Detected ""image/jpeg"" and ""video/mp4""", @"Detected ""image/jpeg"" and ""video/mp4""")]
    public void Redact_RemovesPaths_AndKeepsProgramPaths(string line, string expected)
        => Assert.Equal(Prefix + expected, new ReportRedactor(Context).Redact(Prefix + line));

    [Theory]
    [InlineData(@"Created collection ""Holidays Italy""", @"Created collection ""<name 1>""")]
    [InlineData(@"Created library ""Secret Stuff"" in ""D:\Archive""", @"Created library ""<name 1>"" in ""D:\<folder 1>""")]
    [InlineData(@"Renamed tag ""Birthday of Bob"" failed", @"Renamed tag ""<name 1>"" failed")]
    [InlineData(@"Created collection ""My \""best\"" trip"" now", @"Created collection ""<name 1>"" now")]
    [InlineData(@"SQLite Error 19: 'UNIQUE constraint failed' for grandma", @"SQLite Error 19: 'UNIQUE constraint failed' for <name 1>")]
    [InlineData(@"fts5: syntax error near ""red car at the beach""", @"fts5: syntax error near ""<search text>""")]
    [InlineData(@"Search for Red Car at the Beach took 40 ms", @"Search for <search text> took 40 ms")]
    [InlineData(@"Signed in as ANN-LAPTOP user Ann", @"Signed in as <computer> user <user>")]
    [InlineData(@"Library Family has 2024 items, a Familyfriendly x", @"Library <name 1> has 2024 items, a Familyfriendly x")]
    public void Redact_MasksNamesAndSearchText(string line, string expected)
        => Assert.Equal(Prefix + expected, new ReportRedactor(Context).Redact(Prefix + line));

    [Fact]
    public void Redact_GivesTheSameNameTheSameNumber_ThroughTheReport()
    {
        var redactor = new ReportRedactor(Context);

        string[] lines =
        [
            redactor.Redact(@"Analysing ""D:\Trip\a.jpg"""),
            redactor.Redact(@"Analysing ""D:\Trip\b.jpg"""),
            redactor.Redact(@"Couldn't decode ""a.jpg"""),
            redactor.Redact(@"Grandma and Holidays Italy, then grandma"),
        ];

        Assert.Equal(
            [
                @"Analysing ""D:\<folder 1>\<file 1>.jpg""",
                @"Analysing ""D:\<folder 1>\<file 2>.jpg""",
                @"Couldn't decode ""<file 1>.jpg""",
                "<name 1> and <name 2>, then <name 1>",
            ],
            lines);
    }

    [Fact]
    public void Redact_KeepsTheTimeLevelAndSourceOfAnEntry()
    {
        var line = "2026-12-11 14:07:55.123 +01:00 [INF] MediaFileClassifier.Desktop.Program: Program started";

        Assert.Equal(
            "2026-12-11 14:07:55.123 +01:00 [INF] MediaFileClassifier.Desktop.Program: <name 1> started",
            new ReportRedactor(Context).Redact(line));
    }

    [Fact]
    public void Redact_KeepsTheTypeNamesOfAStackFrame()
    {
        var redactor = new ReportRedactor(Context with { Names = ["Search", "App"] });

        Assert.Equal(
            "   at MediaFileClassifier.UseCases.Search.SearchMediaQueryHandler.Handle() in D:\\<folder 1>\\<file 1>.cs:line 42",
            redactor.Redact("   at MediaFileClassifier.UseCases.Search.SearchMediaQueryHandler.Handle() in D:\\Build\\Handler.cs:line 42"));
    }

    [Fact]
    public void Redact_NeverMasksInsideAPlaceholder()
    {
        var redactor = new ReportRedactor(Context with { Names = ["file", "folder 1", "library"] });

        Assert.Equal(@"""D:\<folder 1>\<file 1>.jpg"" in ""<library>""", redactor.Redact(@"""D:\Trip\a.jpg"" in ""D:\Media\Family.mfc"""));
    }

    [Fact]
    public void Redact_WithAnEmptyContext_StillRemovesPaths()
    {
        Assert.Equal(
            @"Analysing ""C:\<folder 1>\<folder 2>\<file 1>.png""",
            new ReportRedactor(new RedactionContext()).Redact(@"Analysing ""C:\Users\Bob\x.png"""));
    }

    [Fact]
    public void Redact_ANameWithAQuote_IsMaskedAsTheLogWritesIt()
    {
        var redactor = new ReportRedactor(new RedactionContext { Names = ["5\" floppy"] });

        Assert.Equal(@"Tagged ""<name 1>"" twice", redactor.Redact(@"Tagged ""5\"" floppy"" twice"));
    }
}
